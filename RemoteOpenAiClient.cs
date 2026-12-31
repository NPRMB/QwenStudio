using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

internal sealed class RemoteOpenAiClient : ITextInferenceClient
{
    // Process-local, endpoint + model scoped. No keys, prompts or output are cached.
    static readonly Dictionary<string,int> compatibility=new Dictionary<string,int>(StringComparer.Ordinal);
    static void Recall(string key,RequestPlan plan)
    {
        int flags;
        lock(compatibility)if(!compatibility.TryGetValue(key,out flags))return;
        plan.UseMaxCompletionTokens |= (flags&1)!=0;
        plan.OmitTemperature |= (flags&2)!=0;
        plan.OmitTopP |= (flags&4)!=0;
    }

    static void Remember(string key,RequestPlan plan)
    {
        int flags=(plan.UseMaxCompletionTokens?1:0)|(plan.OmitTemperature?2:0)|(plan.OmitTopP?4:0);
        if(flags==0)return;
        lock(compatibility){
            int previous;
            if(compatibility.Count>=128)compatibility.Clear();
            compatibility.TryGetValue(key,out previous);
            compatibility[key]=previous|flags;
        }
    }

    static async Task<string> ReadRejection(HttpResponseMessage response,CancellationToken token)
    {
        using(token.Register(()=>DisposeQuietly(response)))
        try {
            using(var stream=await response.Content.ReadAsStreamAsync().ConfigureAwait(false)){
                byte[] buf=new byte[16384];
                int n=0;
                while(n<buf.Length){
                    int count=await stream.ReadAsync(buf,n,buf.Length-n,token).ConfigureAwait(false);
                    if(count==0)break;
                    n+=count;
                }
                token.ThrowIfCancellationRequested();
                return Encoding.UTF8.GetString(buf,0,n);
            }
        } catch(Exception){token.ThrowIfCancellationRequested();return "";}
    }

    static readonly string[] ForbiddenLlamaFields =
    {
        "top_k",
        "min_p",
        "repeat_penalty",
        "chat_template_kwargs",
        "stream_options"
    };

    static RemoteOpenAiClient()
    {
        try
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        }
        catch (Exception) { }
    }

    readonly Func<DirectorSettings> getSettings;
    readonly SecretStore secretStore;
    readonly HttpClient httpRemote;
    readonly HttpClient httpLoopback;
    bool disposed;

    public DirectorProviderKind ProviderKind { get { return DirectorProviderKind.RemoteOpenAi; } }
    public bool IsLocal { get { return false; } }

    public string DisplayModelName
    {
        get
        {
            DirectorSettings s = GetSettingsSafe();
            return !string.IsNullOrWhiteSpace(s.OnlineModel) ? s.OnlineModel.Trim() : "在线模型";
        }
    }

    public bool IsReady
    {
        get
        {
            if (disposed) return false;
            string chatUrl, modelsUrl, model, apiKey;
            bool isLoopback;
            TextBackendErrorKind errKind;
            string errMsg;
            return ValidateConfig(out chatUrl, out modelsUrl, out model, out apiKey, out isLoopback, out errKind, out errMsg);
        }
    }

    public int EffectiveContext
    {
        get
        {
            DirectorSettings s = GetSettingsSafe();
            return s.OnlineContextLimit > 0 ? s.OnlineContextLimit : 16384;
        }
    }

    public string EffectiveBackendSummary
    {
        get
        {
            return "在线 API · " + DisplayModelName;
        }
    }

    public RemoteOpenAiClient(
        Func<DirectorSettings> getSettings,
        SecretStore secretStore)
    {
        this.getSettings = getSettings;
        this.secretStore = secretStore;

        httpRemote = new HttpClient(new HttpClientHandler
        {
            UseProxy = true,
            AllowAutoRedirect = false
        })
        {
            Timeout = Timeout.InfiniteTimeSpan
        };

        httpLoopback = new HttpClient(new HttpClientHandler
        {
            UseProxy = false,
            AllowAutoRedirect = false
        })
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
    }

    internal static string Endpoint(string value)
    {
        string url, models;
        return NormalizeAndValidateEndpoint(value, out url, out models).Length == 0 ? url : "";
    }

    internal RemoteOpenAiClient Freeze()
    {
        var settings = GetSettingsSafe().Clone();
        var keys = new SecretStore("");
        string endpoint = Endpoint(settings.OnlineBaseUrl);
        keys.Bind(endpoint);
        keys.SetSessionKey(secretStore == null ? "" : secretStore.KeyFor(endpoint));
        return new RemoteOpenAiClient(() => settings, keys);
    }

    public static string NormalizeAndValidateEndpoint(string baseUrl, out string chatCompletionsUrl, out string modelsUrl)
    {
        chatCompletionsUrl = "";
        modelsUrl = "";

        string trimmed = string.IsNullOrWhiteSpace(baseUrl) ? "" : baseUrl.Trim();
        if (trimmed.Length == 0)
            return "请填写在线 API 地址（Base URL）。";

        Uri uri;
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out uri))
            return "在线 API 地址格式无效，请输入完整的 https:// 地址。";

        if (!string.IsNullOrEmpty(uri.UserInfo))
            return "在线 API 地址不得包含内嵌用户名或密码。";

        if (!string.IsNullOrEmpty(uri.Query))
            return "地址请勿包含查询参数，请在专用密钥框中填写密钥。";
        if (!string.IsNullOrEmpty(uri.Fragment))
            return "在线 API 地址不应包含 # 片段标识。";

        if (string.IsNullOrWhiteSpace(uri.Host))
            return "在线 API 地址缺少有效主机名。";

        string scheme = (uri.Scheme ?? "").ToLowerInvariant();
        if (scheme == "https")
        {
            // Allowed for all hosts.
        }
        else if (scheme == "http")
        {
            if (!uri.IsLoopback)
                return "在线 API 默认要求 HTTPS；仅本机回环地址（127.0.0.1 / localhost）允许使用 HTTP。";
        }
        else
        {
            return "在线 API 仅支持 HTTPS（或本机回环 HTTP）协议。";
        }

        string clean = uri.GetLeftPart(UriPartial.Path).TrimEnd('/');
        string query = uri.Query ?? "";

        if (clean.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase))
        {
            chatCompletionsUrl = clean + query;
            modelsUrl = clean.Substring(0, clean.Length - "/chat/completions".Length) + "/models" + query;
        }
        else if (clean.EndsWith("/v1", StringComparison.OrdinalIgnoreCase))
        {
            chatCompletionsUrl = clean + "/chat/completions" + query;
            modelsUrl = clean + "/models" + query;
        }
        else
        {
            chatCompletionsUrl = clean + "/v1/chat/completions" + query;
            modelsUrl = clean + "/v1/models" + query;
        }

        return "";
    }

    public Task EnsureReadyAsync(RuntimeOptions runtime, Action<string> onProgress, CancellationToken token)
    {
        ThrowIfDisposed();
        token.ThrowIfCancellationRequested();

        string chatUrl, modelsUrl, model, apiKey;
        bool isLoopback;
        TextBackendErrorKind errKind;
        string errMsg;
        if (!ValidateConfig(out chatUrl, out modelsUrl, out model, out apiKey, out isLoopback, out errKind, out errMsg))
            throw new DirectorTextException(errKind, errMsg);

        return Task.FromResult(0);
    }

    public Task<int> CountTokensAsync(IList<ChatMessage> messages, CancellationToken token)
    {
        ThrowIfDisposed();
        token.ThrowIfCancellationRequested();
        return Task.FromResult(PromptComposer.EstimateTokensLocal(messages));
    }

    public async Task<CompletionResult> StreamCompletionAsync(
        RequestPlan plan, Action<string> onDelta, Action<string> onStage, CancellationToken token)
    {
        ThrowIfDisposed();
        if (plan == null) throw new ArgumentNullException("plan");
        token.ThrowIfCancellationRequested();

        string chatUrl, modelsUrl, model, apiKey;
        bool isLoopback;
        TextBackendErrorKind errKind;
        string errMsg;
        if (!ValidateConfig(out chatUrl, out modelsUrl, out model, out apiKey, out isLoopback, out errKind, out errMsg))
            throw new DirectorTextException(errKind, errMsg);

        DirectorSettings settings = GetSettingsSafe();
        int timeoutSec = ClampTimeout(settings.OnlineTimeoutSeconds);

        string cacheKey=chatUrl+"\n"+model;
        Recall(cacheKey,plan);
        string jsonBody = WireJson(plan, model);
        TimeSpan silence = TimeSpan.FromSeconds(timeoutSec);

        SafeInvoke(onStage, "正在连接在线 API…");
        Stopwatch sw = Stopwatch.StartNew();

        HttpClient client = isLoopback ? httpLoopback : httpRemote;
        HttpResponseMessage response = null;
        Stream responseStream = null;

        using (var timeoutCts = new CancellationTokenSource(silence)) // silence limit, only model progress can extend the wait
        using (var linked = CancellationTokenSource.CreateLinkedTokenSource(token, timeoutCts.Token))
        {
            try
            {
                using (var request = new HttpRequestMessage(HttpMethod.Post, chatUrl))
                {
                    if (!string.IsNullOrEmpty(apiKey))
                        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
                    request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
                    request.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");

                    response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, linked.Token).ConfigureAwait(false);
                    while (!response.IsSuccessStatusCode)
                    {
                        string errBody = await ReadRejection(response,linked.Token).ConfigureAwait(false);
                        // Each pass must newly disable a rejected parameter, so this ends after at most three retries.
                        if (!plan.AdaptToRejection((int)response.StatusCode, errBody))
                            ThrowClassifiedHttpError((int)response.StatusCode, errBody, apiKey);
                        DisposeQuietly(response);
                        response = null;
                        SafeInvoke(onStage, "服务不支持部分参数，正在按兼容方式重试…");
                        timeoutCts.CancelAfter(silence);
                        using (var again = new HttpRequestMessage(HttpMethod.Post, chatUrl))
                        {
                            if (!string.IsNullOrEmpty(apiKey))
                                again.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
                            again.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
                            again.Content = new StringContent(WireJson(plan, model), Encoding.UTF8, "application/json");
                            response = await client.SendAsync(again, HttpCompletionOption.ResponseHeadersRead, linked.Token).ConfigureAwait(false);
                        }
                    }
                    timeoutCts.CancelAfter(silence);

                    Remember(cacheKey,plan);
                    SafeInvoke(onStage, "等待首字…");
                    responseStream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);

                    var parser = new SseParser();
                    var textBuilder = new StringBuilder(1024);
                    byte[] buffer = new byte[4096];
                    bool gotFirst = false;
                    double firstTokenSec = 0.0;
                    bool sawDone = false;

                    using (linked.Token.Register(delegate
                    {
                        DisposeQuietly(responseStream);
                        DisposeQuietly(response);
                    }))
                    {
                        while (!sawDone)
                        {
                            linked.Token.ThrowIfCancellationRequested();
                            int read;
                            try
                            {
                                read = await responseStream.ReadAsync(buffer, 0, buffer.Length, linked.Token).ConfigureAwait(false);
                            }
                            catch (Exception)
                            {
                                if (token.IsCancellationRequested) throw new OperationCanceledException(token);
                                if (timeoutCts.IsCancellationRequested)
                                    throw new DirectorTextException(TextBackendErrorKind.Timeout, "在线 API 流式响应超时，请稍后重试或适当增大超时时间。");
                                throw;
                            }
                            if (read <= 0) break;
                            long progress=parser.ProgressFrames;
                            List<TextStreamChunk> chunks = parser.Feed(buffer, 0, read);
                            if(parser.ProgressFrames!=progress || chunks.Exists(c=>!String.IsNullOrEmpty(c.FinishReason) || c.IsDone))
                                timeoutCts.CancelAfter(silence);
                            ProcessChunks(chunks, textBuilder, sw, apiKey, ref gotFirst, ref firstTokenSec, ref sawDone, onDelta, onStage);
                        }

                        if (!sawDone && !linked.Token.IsCancellationRequested)
                        {
                            List<TextStreamChunk> tailChunks = parser.Complete();
                            ProcessChunks(tailChunks, textBuilder, sw, apiKey, ref gotFirst, ref firstTokenSec, ref sawDone, onDelta, onStage);
                        }
                    }

                    if (token.IsCancellationRequested) throw new OperationCanceledException(token);
                    if (timeoutCts.IsCancellationRequested)
                        throw new DirectorTextException(TextBackendErrorKind.Timeout, "在线 API 响应超时，请稍后重试。");

                    sw.Stop();
                    double totalSec = sw.Elapsed.TotalSeconds;
                    int compTokens = parser.CompletionTokens > 0 ? parser.CompletionTokens : parser.PredictedN;
                    double tps = parser.PredictedPerSecond > 0
                        ? parser.PredictedPerSecond
                        : (compTokens > 0 ? compTokens / Math.Max(0.001, totalSec) : 0.0);
                    string finalText = SseParser.CleanReply(textBuilder.ToString());

                    var result = new CompletionResult
                    {
                        Text = finalText,
                        FinishReason = parser.LastFinishReason ?? "",
                        IsIncomplete = !parser.IsCleanlyCompleted,
                        PromptTokens = parser.PromptTokens,
                        CompletionTokens = compTokens,
                        FirstTokenSeconds = firstTokenSec,
                        TotalSeconds = totalSec,
                        TokensPerSecond = tps,
                        PeakVramGiB = 0.0,
                        PeakProcessGiB = 0.0
                    };

                    if (result.IsIncomplete)
                    {
                        result.ErrorKind = TextBackendErrorKind.ProtocolError;
                        result.ErrorMessage = "在线 API 流式响应意外中断（未收到结束标记），已保留片段预览但未写入历史。";
                        return result;
                    }

                    if (finalText.Length == 0)
                        throw new DirectorTextException(TextBackendErrorKind.ProtocolError, "在线 API 未返回正文内容，请检查模型配置或输出上限。");

                    return result;
                }
            }
            catch (OperationCanceledException)
            {
                if (token.IsCancellationRequested) throw;
                throw new DirectorTextException(TextBackendErrorKind.Timeout,
                    "在线 API 连续 " + timeoutSec.ToString(CultureInfo.InvariantCulture) + " 秒没有返回新内容，已超时。请检查网络或调整超时设置。");
            }
            catch (DirectorTextException)
            {
                throw;
            }
            catch (HttpRequestException ex)
            {
                throw new DirectorTextException(TextBackendErrorKind.NetworkError,
                    "在线 API 网络请求失败：" + SecretStore.Mask(UnwrapMessage(ex), apiKey), ex);
            }
            catch (WebException ex)
            {
                throw new DirectorTextException(TextBackendErrorKind.NetworkError,
                    "在线 API 网络连接失败：" + SecretStore.Mask(UnwrapMessage(ex), apiKey), ex);
            }
            catch (Exception ex)
            {
                if (token.IsCancellationRequested) throw new OperationCanceledException(token);
                throw new DirectorTextException(TextBackendErrorKind.NetworkError,
                    "在线 API 调用异常：" + SecretStore.Mask(UnwrapMessage(ex), apiKey), ex);
            }
            finally
            {
                DisposeQuietly(responseStream);
                DisposeQuietly(response);
            }
        }
    }

    static string WireJson(RequestPlan plan, string model)
    {
        var body = new Dictionary<string, object>(plan.BuildRequestBody(), StringComparer.Ordinal);
        for (int i = 0; i < ForbiddenLlamaFields.Length; i++)
            body.Remove(ForbiddenLlamaFields[i]);
        body["model"] = model;
        body["stream"] = true;
        return new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Serialize(body);
    }

    public async Task<ProviderTestResult> TestConnectionAsync(CancellationToken token)
    {
        ThrowIfDisposed();
        Stopwatch sw = Stopwatch.StartNew();

        string chatUrl, modelsUrl, model, apiKey;
        bool isLoopback;
        TextBackendErrorKind errKind;
        string errMsg;
        if (!ValidateConfig(out chatUrl, out modelsUrl, out model, out apiKey, out isLoopback, out errKind, out errMsg))
        {
            sw.Stop();
            return new ProviderTestResult
            {
                Success = false,
                Summary = "在线 API 配置不完整",
                Detail = errMsg,
                ErrorKind = errKind,
                LatencyMs = (int)sw.ElapsedMilliseconds
            };
        }

        HttpClient client = isLoopback ? httpLoopback : httpRemote;
        using (var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(Math.Min(60,ClampTimeout(GetSettingsSafe().OnlineTimeoutSeconds)))))
        using (var linked = CancellationTokenSource.CreateLinkedTokenSource(token, timeoutCts.Token))
        {
            try
            {
                using (var req = new HttpRequestMessage(HttpMethod.Get, modelsUrl))
                {
                    if (!string.IsNullOrEmpty(apiKey))
                        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

                    using (var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, linked.Token).ConfigureAwait(false))
                    {
                        int code = (int)resp.StatusCode;
                        if (resp.IsSuccessStatusCode)
                        {
                            sw.Stop();
                            return new ProviderTestResult
                            {
                                Success = true,
                                Summary = "在线 API 连接正常",
                                Detail = "模型列表接口可达（HTTP " + code.ToString(CultureInfo.InvariantCulture) + "）· 目标模型：" + model,
                                ErrorKind = TextBackendErrorKind.None,
                                LatencyMs = (int)sw.ElapsedMilliseconds
                            };
                        }

                        if (code != 404 && code != 405)
                        {
                            string errBody = await ReadRejection(resp,linked.Token).ConfigureAwait(false);
                            sw.Stop();
                            return BuildFailedTestResult(code, errBody, apiKey, (int)sw.ElapsedMilliseconds);
                        }
                    }
                }

                // Fallback probe when gateway disables GET /models (404/405).
                var serializer = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
                var probeBody = new Dictionary<string, object>
                {
                    { "model", model },
                    { "messages", new object[] { new Dictionary<string, object> { { "role", "user" }, { "content", "ping" } } } },
                    { "max_tokens", 1 },
                    { "stream", false }
                };

                string cacheKey=chatUrl+"\n"+model;
                var probe=new RequestPlan{ Provider=DirectorProviderKind.RemoteOpenAi };
                Recall(cacheKey,probe);
                while(true)
                using (var probeReq = new HttpRequestMessage(HttpMethod.Post, chatUrl))
                {
                    if (!string.IsNullOrEmpty(apiKey))
                        probeReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
                    if(probe.UseMaxCompletionTokens){
                        probeBody.Remove("max_tokens");
                        probeBody["max_completion_tokens"]=1;
                    }
                    probeReq.Content = new StringContent(serializer.Serialize(probeBody), Encoding.UTF8, "application/json");

                    using (var probeResp = await client.SendAsync(probeReq,HttpCompletionOption.ResponseHeadersRead, linked.Token).ConfigureAwait(false))
                    {
                        int code = (int)probeResp.StatusCode;
                        if (probeResp.IsSuccessStatusCode)
                        {
                            Remember(cacheKey,probe);
                        sw.Stop();
                            return new ProviderTestResult
                            {
                                Success = true,
                                Summary = "在线 API 连接正常（最小对话探测通过）",
                                Detail = "目标模型：" + model,
                                ErrorKind = TextBackendErrorKind.None,
                                LatencyMs = (int)sw.ElapsedMilliseconds
                            };
                        }

                        string errBody=await ReadRejection(probeResp,linked.Token).ConfigureAwait(false);
                        if(!probe.UseMaxCompletionTokens && probe.AdaptToRejection(code,errBody) && probe.UseMaxCompletionTokens)continue;
                        sw.Stop();
                        return BuildFailedTestResult(code, errBody, apiKey, (int)sw.ElapsedMilliseconds);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                if (token.IsCancellationRequested) throw;
                sw.Stop();
                return new ProviderTestResult
                {
                    Success = false,
                    Summary = "在线 API 连接超时",
                    Detail = "10 秒内未收到响应，请检查网络、代理或 API 地址。",
                    ErrorKind = TextBackendErrorKind.Timeout,
                    LatencyMs = (int)sw.ElapsedMilliseconds
                };
            }
            catch (Exception ex)
            {
                sw.Stop();
                return new ProviderTestResult
                {
                    Success = false,
                    Summary = "在线 API 网络连接失败",
                    Detail = SecretStore.Mask(UnwrapMessage(ex), apiKey),
                    ErrorKind = TextBackendErrorKind.NetworkError,
                    LatencyMs = (int)sw.ElapsedMilliseconds
                };
            }
        }
    }

    public Task UnloadAsync()
    {
        return Task.FromResult(0);
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        DisposeQuietly(httpRemote);
        DisposeQuietly(httpLoopback);
    }

    bool ValidateConfig(
        out string chatUrl, out string modelsUrl, out string model, out string apiKey,
        out bool isLoopback, out TextBackendErrorKind errKind, out string errMsg)
    {
        chatUrl = "";
        modelsUrl = "";
        model = "";
        apiKey = "";
        isLoopback = false;
        errKind = TextBackendErrorKind.None;
        errMsg = "";

        DirectorSettings s = GetSettingsSafe();
        string urlErr = NormalizeAndValidateEndpoint(s.OnlineBaseUrl, out chatUrl, out modelsUrl);
        if (!string.IsNullOrEmpty(urlErr))
        {
            errKind = TextBackendErrorKind.ProtocolError;
            errMsg = urlErr;
            return false;
        }

        if (!s.Enabled || !s.OnlineDataScopeAccepted || s.ApprovedEndpoint != chatUrl)
        {
            errKind = TextBackendErrorKind.AuthError;
            errMsg = "请先确认当前服务地址和发送范围。";
            return false;
        }
        Uri parsed = new Uri(chatUrl);
        isLoopback = parsed.IsLoopback;

        model = string.IsNullOrWhiteSpace(s.OnlineModel) ? "" : s.OnlineModel.Trim();
        if (model.Length == 0)
        {
            errKind = TextBackendErrorKind.ProtocolError;
            errMsg = "请填写在线 API 模型名称（Model ID）。";
            return false;
        }

        apiKey = secretStore != null ? secretStore.KeyFor(chatUrl) : "";
        if (!isLoopback && string.IsNullOrWhiteSpace(apiKey))
        {
            errKind = TextBackendErrorKind.AuthError;
            errMsg = "请先填写在线 API Key。";
            return false;
        }

        return true;
    }

    DirectorSettings GetSettingsSafe()
    {
        DirectorSettings s = getSettings != null ? getSettings() : null;
        return s ?? new DirectorSettings();
    }

    static int ClampTimeout(int seconds)
    {
        if (seconds <= 0) return 120;
        if (seconds < 5) return 5;
        if (seconds > 600) return 600;
        return seconds;
    }

    static void ProcessChunks(
        List<TextStreamChunk> chunks,
        StringBuilder textBuilder,
        Stopwatch sw,
        string apiKey,
        ref bool gotFirst,
        ref double firstTokenSec,
        ref bool sawDone,
        Action<string> onDelta,
        Action<string> onStage)
    {
        for (int i = 0; i < chunks.Count; i++)
        {
            TextStreamChunk chunk = chunks[i];
            if (!string.IsNullOrEmpty(chunk.ErrorMessage))
            {
                throw new DirectorTextException(TextBackendErrorKind.ProtocolError,
                    "在线 API 返回流式错误：" + SecretStore.Mask(chunk.ErrorMessage, apiKey));
            }
            if (!string.IsNullOrEmpty(chunk.Delta))
            {
                if (!gotFirst)
                {
                    gotFirst = true;
                    firstTokenSec = sw.Elapsed.TotalSeconds;
                    SafeInvoke(onStage, "生成中…");
                }
                textBuilder.Append(chunk.Delta);
                SafeInvoke(onDelta, chunk.Delta);
            }
            if (chunk.IsDone)
            {
                sawDone = true;
                break;
            }
        }
    }

    static void ThrowClassifiedHttpError(int statusCode, string rawBody, string apiKey)
    {
        string detail = FormatHttpDetail(statusCode, rawBody, apiKey);
        TextBackendErrorKind kind = MapHttpStatus(statusCode);
        throw new DirectorTextException(kind, detail);
    }

    static ProviderTestResult BuildFailedTestResult(int statusCode, string rawBody, string apiKey, int latencyMs)
    {
        TextBackendErrorKind kind = MapHttpStatus(statusCode);
        string summary;
        if (kind == TextBackendErrorKind.AuthError) summary = "在线 API 鉴权失败（HTTP " + statusCode.ToString(CultureInfo.InvariantCulture) + "）";
        else if (kind == TextBackendErrorKind.RateLimit) summary = "在线 API 触发限流（HTTP 429）";
        else if (kind == TextBackendErrorKind.Timeout) summary = "在线 API 网关超时（HTTP " + statusCode.ToString(CultureInfo.InvariantCulture) + "）";
        else summary = "在线 API 返回错误（HTTP " + statusCode.ToString(CultureInfo.InvariantCulture) + "）";

        return new ProviderTestResult
        {
            Success = false,
            Summary = summary,
            Detail = FormatHttpDetail(statusCode, rawBody, apiKey),
            ErrorKind = kind,
            LatencyMs = latencyMs
        };
    }

    static TextBackendErrorKind MapHttpStatus(int statusCode)
    {
        if (statusCode == 401 || statusCode == 403) return TextBackendErrorKind.AuthError;
        if (statusCode == 429) return TextBackendErrorKind.RateLimit;
        if (statusCode == 408 || statusCode == 504) return TextBackendErrorKind.Timeout;
        if (statusCode >= 500) return TextBackendErrorKind.NetworkError;
        return TextBackendErrorKind.ProtocolError;
    }

    static string FormatHttpDetail(int statusCode, string rawBody, string apiKey)
    {
        string snippet = Truncate(SecretStore.Mask(rawBody ?? "", apiKey), 280);
        string codeText = statusCode.ToString(CultureInfo.InvariantCulture);

        if (statusCode == 401 || statusCode == 403)
            return "在线 API 鉴权失败（HTTP " + codeText + "），请检查 API Key 权限或有效性" + (snippet.Length > 0 ? "：" + snippet : "。");
        if (statusCode == 429)
            return "在线 API 请求频率或额度受限（HTTP 429），请稍后重试" + (snippet.Length > 0 ? "：" + snippet : "。");
        if (statusCode == 404)
            return "在线 API 路径或模型不存在（HTTP 404），请检查 Base URL 与模型名" + (snippet.Length > 0 ? "：" + snippet : "。");
        if (statusCode == 400 || statusCode == 422)
            return "在线 API 拒绝请求参数（HTTP " + codeText + "）" + (snippet.Length > 0 ? "：" + snippet : "。");
        if (statusCode == 408 || statusCode == 504)
            return "在线 API 服务端响应超时（HTTP " + codeText + "），请稍后重试。";
        if (statusCode >= 500)
            return "在线 API 服务端内部错误（HTTP " + codeText + "）" + (snippet.Length > 0 ? "：" + snippet : "。");
        return "在线 API 返回 HTTP " + codeText + (snippet.Length > 0 ? "：" + snippet : "。");
    }

    static string UnwrapMessage(Exception ex)
    {
        Exception cur = ex;
        while (cur.InnerException != null) cur = cur.InnerException;
        return cur.Message ?? ex.Message ?? "未知网络错误";
    }

    static string Truncate(string s, int maxLen)
    {
        if (string.IsNullOrEmpty(s)) return "";
        string singleLine = s.Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' ').Trim();
        return singleLine.Length <= maxLen ? singleLine : singleLine.Substring(0, maxLen) + "…";
    }

    static void SafeInvoke(Action<string> callback, string value)
    {
        if (callback == null) return;
        try { callback(value); }
        catch (Exception) { }
    }

    static void DisposeQuietly(IDisposable d)
    {
        if (d == null) return;
        try { d.Dispose(); }
        catch (Exception) { }
    }

    void ThrowIfDisposed()
    {
        if (disposed) throw new ObjectDisposedException("RemoteOpenAiClient");
    }
}
