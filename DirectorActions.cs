using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

internal sealed partial class Desk
{
    bool installingRuntime;
    async void InstallRuntimeZips()
    {
        if (TextWorking) return;
        if (llamaClient.IsReady) { ShowDirectorBanner("请先卸载文字模型，再部署运行库。",true); return; }
        string folder;
        using (var picker = new System.Windows.Forms.FolderBrowserDialog { Description = "选择包含 b13810 官方 ZIP 的目录，程序只写入画室自管 TextEngine 目录。", ShowNewFolderButton = false })
        {
            if (picker.ShowDialog(new Win32Owner(new System.Windows.Interop.WindowInteropHelper(win).Handle)) != System.Windows.Forms.DialogResult.OK) return;
            folder = picker.SelectedPath;
        }
        var cts = new System.Threading.CancellationTokenSource();
        installingRuntime = true;
        activeTextUiCts = cts;
        ++scanTicket;
        UpdateDirectorStatusUI();
        ShowDirectorBanner("正在校验并部署运行包…",false);
        try
        {
            string home = StudioSetup.Home;
            string modelRoot = directorSettings.ModelsRoot;
            string runtimeRoot = Path.Combine(home,"TextEngine","runtime");
            var scan = await Task.Run(() => {
                string error = Deploy.CheckHome(new Plan { Home=home });
                if (!String.IsNullOrEmpty(error)) throw new IOException(error);
                bool found = false;
                foreach (var pack in TextAssets.LoadManifest().RuntimePacks)
                {
                    string zip = Path.Combine(folder,pack.Name);
                    if (!File.Exists(zip)) continue;
                    TextAssets.ExtractRuntimePackIfNeeded(zip,pack,runtimeRoot,null,cts.Token);
                    found = true;
                }
                if (!found) throw new IOException("未找到官方 b13810 ZIP，请核对文件名。");
                var result = TextAssets.ProbeQuick(home,"",modelRoot,runtimeRoot);
                foreach (var backend in result.BackendExePaths)
                    if (!TextAssets.RuntimeMatches(backend.Value,backend.Key,true,null,cts.Token,true))
                        throw new IOException("运行库不完整，请重新下载 " + backend.Key + " 运行包。");
                if (!result.AnyRuntimeReady) throw new IOException("运行库不完整。CUDA 需要主程序包和 cudart 依赖包，也可使用 CPU 或 Vulkan 包。");
                return result;
            },cts.Token);
            if (closing || cts.IsCancellationRequested) return;
            cachedTextScan = scan;
            directorSettings.RuntimeRoot = scan.RuntimeRoot;
            directorSettings.RuntimeOrigin = "app_owned";
            SaveDirectorSettingsQuietly();
            UpdateLocalSummaryText();
            ShowDirectorBanner("已验证并部署运行库。权重仍按原路径读取。",false);
        }
        catch (OperationCanceledException) { if (!closing) ShowDirectorBanner("已取消部署。",false); }
        catch (Exception ex) { if (!closing) ShowDirectorBanner(ex.Message,true); }
        finally
        {
            installingRuntime = false;
            activeTextUiCts = null;
            cts.Dispose();
            if (!closing) UpdateDirectorStatusUI();
        }
    }

    bool restoreMode;
    int restoreRevision, scanTicket;
    bool LocalReady(TextEnvironmentScan scan)
    {
        return scan != null && scan.WeightsReady && (!directorSettings.RepairLora || scan.RepairReady)
            && scan.AnyRuntimeReady && (directorSettings.Backend == "auto" || scan.BackendExePaths.ContainsKey(directorSettings.Backend));
    }

    Task<TextEnvironmentScan> ScanPickedAsync(string picked, string home, string downloads, bool runtimeOnly = false)
    {
        string models = directorSettings.ModelsRoot;
        string runtime = directorSettings.RuntimeRoot;
        if (cachedTextScan != null)
        {
            if (cachedTextScan.WeightsReady) models = cachedTextScan.ModelsRoot;
            if (cachedTextScan.AnyRuntimeReady) runtime = cachedTextScan.RuntimeRoot;
        }
        return Task.Run(() => {
            var scan = TextAssets.ProbeQuick(home,downloads,picked,picked);
            if (runtimeOnly) return TextAssets.ProbeQuick(home,downloads,models,picked);
            if (scan.AnyRuntimeReady && !scan.WeightsReady)
                return TextAssets.ProbeQuick(home,downloads,models,picked);
            return TextAssets.ProbeQuick(home,downloads,picked,scan.AnyRuntimeReady ? scan.RuntimeRoot : runtime);
        });
    }

    bool ValidateLength()
    {
        string value = DBox("dirCustomLength").Text.Trim();
        int n;
        if (value.Length == 0 || (int.TryParse(value,out n) && n >= 1 && n <= 2000)) return true;
        ShowDirectorBanner("自定义长度必须为 1–2000。请修正或清空。",true);
        return false;
    }

    bool ApplyTurn(HistoryTurn turn, bool generate)
    {
        if (turn == null || !turn.CanApply(directorSession.State.Mode) || TextWorking) return false;
        if (Busy || loadingRefs || (generate && (!online || !B("generate").IsEnabled)))
        {
            ShowDirectorBanner("画室正在处理任务或尚未就绪，请稍后再试。",true);
            return false;
        }
        var mode = directorSession.State.Mode;
        bool target = mode == DirectorMode.ImageToImage || (mode != DirectorMode.TextToImage && (turn.SourceEdit ?? editing));
        if (generate && target && refs[0] == null)
        {
            ShowDirectorBanner("图生图需要原图。请先添加原图，或仅应用稿件。",true);
            return false;
        }
        if (turn.PromptVersion != promptRevision || (target && turn.ReferenceVersion != referenceRevision)
            || turn.SourceEdit != editing || (target != editing && !String.IsNullOrEmpty(prompts[target ? 1 : 0])))
        {
            ShowDirectorModal("来源已改变", "提示词、画室模式或参考图已变化，请核对后再替换。",turn.AssistantText,null,null,
                generate ? "覆盖并生成" : "覆盖当前内容", () => {
                    CloseDirectorModal();
                    if (Busy || loadingRefs || TextWorking || (generate && !online)) return;
                    ApplyPromptFromDirector(turn.AssistantText.Trim(),target,true);
                    CloseDirector();
                    if (generate) Generate();
                }, "取消", CloseDirectorModal);
            return false;
        }
        ApplyPromptFromDirector(turn.AssistantText.Trim(),target,true);
        CloseDirector();
        return true;
    }

    bool Approved()
    {
        string endpoint = RemoteOpenAiClient.Endpoint(directorSettings.OnlineBaseUrl);
        return endpoint.Length > 0 && directorSettings.OnlineDataScopeAccepted && endpoint == directorSettings.ApprovedEndpoint;
    }

    void ApproveEndpoint()
    {
        if (TextWorking) return;
        string url = RemoteOpenAiClient.Endpoint(directorSettings.OnlineBaseUrl);
        if (url == "") { ShowDirectorBanner("请输入有效的 HTTPS 地址或本机回环地址，不含查询参数。",true); return; }
        ShowDirectorModal("确认在线文字服务",url,
            "当前输入、对话历史、固定要求与预设规则将发送至上方地址。不会附带图片。请勿在正文中填写私密信息。切换地址后需重新确认。",null,null,
            "确认并启用", () => {
                if (url != RemoteOpenAiClient.Endpoint(directorSettings.OnlineBaseUrl)) return;
                directorSettings.ApprovedEndpoint = url;
                directorSettings.OnlineDataScopeAccepted = true;
                secretStore.Bind(url);
                directorSettings.OnlineRememberKey = secretStore.HasPersistedKey && secretStore.HasEffectiveKey;
                SaveDirectorSettingsQuietly();
                CloseDirectorModal();
                SyncDirectorControlsFromSession();
                UpdateDirectorStatusUI();
                ShowDirectorBanner("已确认服务。请核对模型名称与密钥。",false);
            }, "取消", CloseDirectorModal);
    }
}