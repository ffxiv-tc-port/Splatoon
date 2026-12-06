using ECommons.Hooks;
using ECommons.Hooks.ActionEffectTypes;
using ECommons.LanguageHelpers;
using FFXIVClientStructs.FFXIV.Client.Game;
using Splatoon.Gui.Scripting;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;

namespace Splatoon.SplatoonScripting;

internal static partial class ScriptingProcessor
{
    private static ImmutableList<SplatoonScript> ScriptsInternal = [];
    internal static IReadOnlyList<SplatoonScript> Scripts => ScriptsInternal;
    /// <summary>每一筆自帶 path／isFirst／ignoreCache：編譯執行緒只由第一個呼叫者開，lambda 捕獲的參數不代表後面出佇列的那筆。</summary>
    internal static ConcurrentQueue<(string code, string path, bool isFirst, bool ignoreCache)> LoadScriptQueue = new();
    /// <summary>
    /// 編譯器執行緒是否正在跑。<b>唯讀</b>；要取得所有權請對
    /// <see cref="ThreadIsRunningFlag"/> 做 <c>Interlocked.CompareExchange</c>，
    /// 不要再寫成「先讀再寫」。
    /// </summary>
    /// <remarks>
    /// 🔴 <see cref="CompileAndLoad"/> 是從<b>多條背景執行緒</b>進來的
    /// （<see cref="DownloadScript"/>／<see cref="ReloadAll"/>／<see cref="ReloadScript"/>／
    /// <see cref="ReloadScripts"/> 全都把它包在 <c>Task.Run</c> 裡），「先讀再寫」會讓
    /// 兩條同時讀到 <see langword="false"/> 而各自開一條編譯器執行緒。
    /// ⚠️ 失敗形式不是崩潰而是<b>靜默的重工</b>：兩條搶寫同一份腳本快取檔（<c>IOException</c> 只進 log），
    /// 尾端的 <c>BlockingBeginUpdate</c> 跑兩次，先收工的那一條還會把旗標清掉、UI 顯示「不忙」。
    /// </remarks>
    internal static bool ThreadIsRunning => Volatile.Read(ref ThreadIsRunningFlag) != 0;

    /// <summary><see cref="ThreadIsRunning"/> 的後備欄位。0 ＝沒有人在跑，1 ＝已經有一條編譯器執行緒擁有它。</summary>
    private static int ThreadIsRunningFlag;

    /// <summary>
    /// 台服分支的腳本策展來源。上游的腳本版本閘門只比對「同名腳本的遠端版本較大」、不檢查 API 世代,
    /// 而覆寫是就地寫檔不留備份 —— 指向上游會讓我們針對台服修過的腳本被國際服版本靜默蓋掉。
    /// 刻意使用 "HEAD" 而不是寫死分支名:HEAD 永遠跟著 repo 的預設分支走。
    /// 寫死分支在改名/換版本分支之後會 404,而這裡的下載失敗只會被 e.Log() 吞掉,
    /// 使用者看不到任何徵兆。
    /// </summary>
    internal const string ScriptRepoBaseURL = "https://raw.githubusercontent.com/ffxiv-tc-port/Splatoon/HEAD/SplatoonScripts";

    // 只信任本 org（判準見 TrustedScriptUrl）：上游腳本針對國際服寫，在台服可能讀錯資料。
    // 要信任其他來源由使用者自己加進 ExtraTrustedRepos。
    internal static ImmutableList<BlacklistData> Blacklist = ImmutableList<BlacklistData>.Empty;
    internal static volatile bool UpdateCompleted = false;
    internal static List<string> ForceUpdate = [];

    internal static void AddScript(SplatoonScript script)
    {
        AssertOnFrameworkThread();
        ScriptsInternal = ScriptsInternal.Add(script);
        S.InfoBar?.Update(true);
    }

    internal static void RemoveScript(SplatoonScript script)
    {
        AssertOnFrameworkThread();
        ScriptsInternal = ScriptsInternal.Remove(script);
        S.InfoBar?.Update(true);
    }

    internal static void RemoveScripts(Predicate<SplatoonScript> predicate)
    {
        AssertOnFrameworkThread();
        ArgumentNullException.ThrowIfNull(predicate);
        ScriptsInternal = ScriptsInternal.RemoveAll(predicate);
        S.InfoBar?.Update(true);
    }

    internal static void ClearScripts()
    {
        AssertOnFrameworkThread();
        ScriptsInternal = ScriptsInternal.Clear();
        S.InfoBar?.Update(true);
    }

    /// <summary>
    /// 這幾個腳本清單的異動只能在 framework thread 上做。
    /// ⚠️ 判準要跟 Dalamud <b>一模一樣</b>:<c>Framework.RunOnFrameworkThread</c> 在
    /// <c>IsInFrameworkUpdateThread</c> <b>或</b> <c>IsFrameworkUnloading</c> 為真時就地執行。
    /// 卸載期間是後者為真、前者為假(<c>Dispose() -> RunOnFrameworkThread -> ClearScripts</c>),
    /// 所以兩者都要放行;真正的跨執行緒誤用仍然照樣被抓。
    /// </summary>
    private static void AssertOnFrameworkThread()
    {
        if(Svc.Framework.IsInFrameworkUpdateThread || Svc.Framework.IsFrameworkUnloading)
        {
            return;
        }

        PluginLog.Error($"Operation performed outside of allowed bounds. Please report this to developer.\n{new StackTrace(true)}");
    }

    internal static bool AnyScriptUsesPriority(uint? territory = null)
    {
        territory ??= Svc.ClientState.TerritoryType;
        return ScriptingProcessor.Scripts.Any(x => !x.IsDisabledByUser && x.InternalData.ContainsPriorityLists() && x.ValidTerritories?.Contains(territory.Value) == true);
    }

    internal static string ExtractNamespaceFromCode(string code)
    {
        var regex = NamespaceRegex();
        var matches = regex.Match(code);
        if(matches.Success && matches.Groups.Count > 1)
        {
            return matches.Groups[1].Value;
        }
        return null;
    }

    internal static string ExtractClassFromCode(string code)
    {
        var regex = ClassRegex();
        var matches = regex.Match(code);
        if(matches.Success && matches.Groups.Count > 1)
        {
            return matches.Groups[1].Value;
        }
        return null;
    }

    internal static void BlockingBeginUpdate(bool force = false)
    {
        if(UpdateCompleted || force)
        {
            Blacklist = ImmutableList<BlacklistData>.Empty;

            try
            {
                PluginLog.Debug($"Starting downloading blacklist...");
                var result = P.HttpClient.GetAsync($"{ScriptRepoBaseURL}/blacklist.csv").Result;
                OrgDownloadLog.Report("腳本黑名單", $"{ScriptRepoBaseURL}/blacklist.csv", result);
                result.EnsureSuccessStatusCode();
                PluginLog.Debug($"Blacklist download complete");
                var blacklist = result.Content.ReadAsStringAsync().Result;

                foreach(var line in blacklist.Replace("\r", "").Split("\n"))
                {
                    var data = line.Split(",");
                    if(data.Length == 2 && int.TryParse(data[1], out var ver))
                    {
                        Blacklist = Blacklist.Add(new(data[0], ver));
                        PluginLog.Debug($"Found new valid blacklist data: {data[0]} v{ver}");
                    }
                    else
                    {
                        PluginLog.Debug($"Found invalid blacklist data: {line}");
                    }
                }
            }
            catch(Exception e)
            {
                e.Log();
            }

            Svc.Framework.RunOnFrameworkThread(delegate
            {
                // 下載期間插件可能已卸載；排進框架執行緒的委派不會隨卸載取消。
                if(P == null || P.Disposed) return;
                PluginLog.Information($"Blacklist: {Blacklist.Select(x => $"{x.FullName} v{x.Version}").Print()}");
                foreach(var x in Scripts)
                {
                    x.InternalData.Allowed = true;
                    if(Blacklist.Any(z => z.FullName == x.InternalData.FullName && z.Version >= (x.Metadata?.Version ?? 0)))
                    {
                        PluginLog.Information($"Script {x.InternalData.FullName} is blacklisted and will not be enabled");
                        x.InternalData.Blacklisted = true;
                    }
                    x.UpdateState();
                    PluginLog.Debug($"Processed script {x.InternalData.FullName}");
                }
            }).Wait();
            UpdateCompleted = true;

            try
            {
                // 自動更新與「可用腳本」瀏覽器共用 DownloadUpdateLists() 的同一次下載結果
                // 與同一則 PluginLog.Fatal 警告。合併順序:官方清單在前,每條 ExtraUpdateLinks 接在後面。
                var updateLists = DownloadUpdateLists();
                // 順手把已經拿到手的清單餵給瀏覽器快取 —— 不多發一次請求。
                // Ingest 自己吞例外,絕不讓瀏覽器的解析問題打斷既有的更新流程。
                ScriptCatalog.Ingest(updateLists);
                var updateList = updateLists.Select(x => x.Content).Join("\n");

                List<string> Updates = [];
                foreach(var line in updateList.Replace("\r", "").Split("\n"))
                {
                    var data = line.Split(",");
                    if(data.Length >= 3 && int.TryParse(data[1], out var ver))
                    {
                        PluginLog.Debug($"Found new valid update data: {data[0]} v{ver} = {data[2]}");
                        if((ForceUpdate != null && ForceUpdate.Contains(data[0])) || Scripts.Any(x => x.InternalData.FullName == data[0] && ((x.Metadata?.Version ?? 0) < ver || TabScripting.ForceUpdate))) // possible CME
                        {
                            PluginLog.Debug($"Adding  {data[2]} to download list");
                            Updates.Add(new(data[2]));
                        }
                    }
                    else
                    {
                        PluginLog.Debug($"Found invalid update data: {line}");
                    }
                }
                ForceUpdate = null;
                foreach(var x in Updates)
                {
                    PluginLog.Information($"Downloading script from {x}");
                    BlockingDownloadScript(x, true);
                }
            }
            catch(Exception e)
            {
                e.Log();
            }
        }
        else
        {
            PluginLog.Error("Can not start new update before previous has finished");
        }
    }

    /// <summary>
    /// 下載腳本更新清單的原始文字。回傳的第一筆一定是本 fork 的官方清單(Source 為 null),
    /// 其後每一筆對應使用者自行設定的 ExtraUpdateLinks 一條,Source 就是那條網址本身。
    /// 自動更新與「可用腳本瀏覽器」共用同一次下載、同一則 PluginLog.Fatal 警告(刻意留著的,不要拿掉)。
    /// 🔴 這個方法沿用既有的 .Result 同步寫法,會阻塞呼叫執行緒,只能在背景執行緒呼叫。
    /// 🔴 官方清單下載失敗時會擲例外(EnsureSuccessStatusCode);使用者自訂清單下載失敗只記 log 並略過。
    /// </summary>
    internal static List<(string Source, string Content)> DownloadUpdateLists()
    {
        List<(string Source, string Content)> ret = [];
        PluginLog.Debug($"Starting downloading update list...");
        var result = P.HttpClient.GetAsync($"{ScriptRepoBaseURL}/update.csv").Result;
        OrgDownloadLog.Report("腳本更新清單", $"{ScriptRepoBaseURL}/update.csv", result);
        result.EnsureSuccessStatusCode();
        PluginLog.Debug($"Update list downloaded");
        ret.Add((null, result.Content.ReadAsStringAsync().Result));

        var extra = P.Config.ExtraUpdateLinks.Split("\n", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach(var x in extra)
        {
            if(x.Length > 0)
            {
                try
                {
                    PluginLog.Fatal($"!!! WARNING !!! Processing script update list {x}. THIS IS UNSAFE. IF YOU DID NOT ADDED THIS URL, IMMEDIATELY TERMINATE THE GAME AND CONTACT SPLATOON PLUGIN SUPPORT ASAP.");
                    PluginLog.Debug($"Starting downloading custom update list...");
                    var extraResult = P.HttpClient.GetAsync(x).Result;
                    OrgDownloadLog.Report("自訂腳本更新清單", x, extraResult);
                    extraResult.EnsureSuccessStatusCode();
                    PluginLog.Debug($"Custom update list downloaded");
                    ret.Add((x, extraResult.Content.ReadAsStringAsync().Result));
                }
                catch(Exception e)
                {
                    e.Log();
                }
            }
        }
        return ret;
    }

    internal static bool IsUrlTrusted(string url)
    {
        var extra = P.Config.ExtraTrustedRepos.Split("\n", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach(var x in extra)
        {
            if(x.Length > 0 && TrustedScriptUrl.MatchesPrefix(url, x)) return true;
        }
        return TrustedScriptUrl.IsOrgUrl(url);
    }

    internal static void DownloadScript(string url, bool isFirst)
    {
        Task.Run(delegate
        {
            BlockingDownloadScript(url, isFirst);
        });

        Notify.Info("Downloading script from trusted URL...".Loc());
    }

    private static void BlockingDownloadScript(string url, bool isFirst)
    {
        try
        {
            // 改用 GetAsync 是為了在 EnsureSuccessStatusCode 擲例外之前先拿到狀態碼:
            // 自家 repo 轉私有後沒填權杖就是 404,原本只會留下一行難以歸因的例外。
            var response = P.HttpClient.GetAsync(url).Result;
            OrgDownloadLog.Report("腳本檔", url, response);
            response.EnsureSuccessStatusCode();
            var result = response.Content.ReadAsStringAsync().Result;
            CompileAndLoad(result, null, isFirst, true);
        }
        catch(Exception e)
        {
            e.Log();
        }
    }

    internal static void ReloadAll()
    {
        P.ScriptUpdateWindow.Reset();
        if(ThreadIsRunning)
        {
            DuoLog.Error("Can not reload yet, please wait");
            return;
        }
        UpdateCompleted = false;
        Scripts.Each(x => x.Disable());
        ClearScripts();
        // Directory enumeration and file reads are disk I/O and can be slow with many scripts;
        // run them off the UI/framework thread. CompileAndLoad itself only enqueues onto a
        // ConcurrentQueue and (if needed) starts the existing compiler Thread, so it's safe to
        // call from here; that thread already publishes results back via RunOnFrameworkThread.
        Task.Run(() =>
        {
            var dir = Path.Combine(Svc.PluginInterface.GetPluginConfigDirectory(), "Scripts");
            if(!Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }
            foreach(var f in Directory.GetFiles(dir, "*.cs", SearchOption.AllDirectories))
            {
                CompileAndLoad(File.ReadAllText(f, Encoding.UTF8), f, true);
            }
        });
    }

    internal static void ReloadScript(SplatoonScript s, bool ignoreCache = false)
    {
        if(ThreadIsRunning)
        {
            DuoLog.Error("Can not reload yet, please wait");
            return;
        }
        s.Disable();
        RemoveScript(s);
        // File read is disk I/O; background it (see ReloadAll comment above).
        Task.Run(() =>
        {
            CompileAndLoad(File.ReadAllText(s.InternalData.Path, Encoding.UTF8), s.InternalData.Path, false, ignoreCache);
        });
    }

    internal static void ReloadScripts(IEnumerable<SplatoonScript> scripts, bool isFirst)
    {
        if(ThreadIsRunning)
        {
            DuoLog.Error("Can not reload yet, please wait");
            return;
        }
        // Materialize first: Disable()/RemoveScript() must run on the framework thread now
        // (RemoveScript mutates the shared ScriptsInternal list and asserts as much), while the
        // file reads below are backgrounded, so we can't lazily re-enumerate `scripts` later.
        var scriptsList = scripts as IReadOnlyCollection<SplatoonScript> ?? scripts.ToList();
        foreach(var s in scriptsList)
        {
            s.Disable();
            RemoveScript(s);
        }
        // File reads are disk I/O; background them (see ReloadAll comment above).
        Task.Run(() =>
        {
            foreach(var s in scriptsList)
            {
                CompileAndLoad(File.ReadAllText(s.InternalData.Path, Encoding.UTF8), s.InternalData.Path, isFirst);
            }
        });
    }

    internal static void CompileAndLoad(string sourceCode, string fpath, bool isFirst, bool ignoreCache = false)
    {
        PluginLog.Debug($"Requested script loading");
        LoadScriptQueue.Enqueue((sourceCode, fpath, isFirst, ignoreCache));
        // 🔴 取得所有權必須是不可分割的一步。原本的「先讀再寫」在兩條背景執行緒同時
        //    進來時會各自開一條編譯器執行緒（成因與後果見 ThreadIsRunning 的註解）。
        //    CompareExchange 回傳的是「換之前的舊值」，所以 == 0 才代表這一次是我搶到的；
        //    搶輸的那一條什麼都不做就好 —— 腳本已經進了 LoadScriptQueue，
        //    正在跑的那條編譯器執行緒會把它撿走（它閒置 10 輪才收工）。
        if(Interlocked.CompareExchange(ref ThreadIsRunningFlag, 1, 0) == 0)
        {
            PluginLog.Debug($"Beginning new thread");
            new Thread(() =>
            {
                var openUpdatePopup = isFirst;
                try
                {
                    PluginLog.Debug($"Compiler thread started");
                    var idleCount = 0;
                    var scriptCacheDirectory = Path.Combine(Svc.PluginInterface.GetPluginConfigDirectory(), "ScriptCache");
                    if(!Directory.Exists(scriptCacheDirectory))
                    {
                        Directory.CreateDirectory(scriptCacheDirectory);
                    }
                    DeleteStaleCacheFiles(scriptCacheDirectory);
                    while(idleCount < 10)
                    {
                        if(LoadScriptQueue.TryDequeue(out var result))
                        {
                            openUpdatePopup |= result.isFirst;
                            // result.path 在覆寫既有腳本時會被改成舊腳本的路徑；失敗清單一律記排進佇列時的路徑。
                            var queuedPath = result.path;
                            try
                            {
                                byte[] code = null;
                                byte[] pdb = null;
                                string cacheFile = null;
                                string cacheFilePdb = null;
                                var fromCache = false;
                                if(!P.Config.DisableScriptCache)
                                {
                                    var md5 = MD5.HashData(Encoding.UTF8.GetBytes(result.code)).Select(x => $"{x:X2}").Join("");
                                    cacheFile = Path.Combine(scriptCacheDirectory, $"{md5}-{P.loader.splatoonVersion}.bin");
                                    cacheFilePdb = Path.Combine(scriptCacheDirectory, $"{md5}-{P.loader.splatoonVersion}.pdb");
                                    PluginLog.Debug($"Cache path: {cacheFile}, {cacheFilePdb}");
                                    if(!result.ignoreCache && File.Exists(cacheFile) && File.Exists(cacheFilePdb))
                                    {
                                        PluginLog.Debug($"Loading from cache...");
                                        code = File.ReadAllBytes(cacheFile);
                                        pdb = File.ReadAllBytes(cacheFilePdb);
                                        fromCache = true;
                                    }
                                    else
                                    {
                                        PluginLog.Debug($"Compiling...");
                                        var data = Compiler.Compile(result.code, result.path == null ? "" : Path.GetFileNameWithoutExtension(result.path), result.path);
                                        code = data?.Assembly;
                                        pdb = data?.Pdb;
                                        if(code != null && pdb != null)
                                        {
                                            WriteCacheFile(cacheFile, code);
                                            WriteCacheFile(cacheFilePdb, pdb);
                                            PluginLog.Debug($"Compiled and saved");
                                        }
                                    }
                                }
                                else
                                {
                                    PluginLog.Debug($"Compiling, cache bypassed...");
                                    var data = Compiler.Compile(result.code, result.path == null ? "" : Path.GetFileNameWithoutExtension(result.path), result.path);
                                    code = data?.Assembly;
                                    pdb = data?.Pdb;
                                }
                                if(code != null && pdb != null)
                                {
                                    var assemblyLoaded = false;
                                    Action loadOnFramework = delegate
                                    {
                                        if(IsShuttingDown)
                                        {
                                            // 關遊戲途中 RunOnFrameworkThread 會在編譯執行緒上就地執行，不在這裡載入腳本。
                                            PluginLog.Information("Script loading skipped: framework is unloading");
                                            assemblyLoaded = true;
                                        }
                                        else if(P != null && !P.Disposed)
                                        {
                                            var assembly = Compiler.Load(code, pdb, fromCache);
                                            if(assembly == null) return;
                                            assemblyLoaded = true;
                                            foreach(var t in assembly.GetTypes())
                                            {
                                                // 🔴 腳本是靠「直接基底類別的全名」被認出來的,泛型基底 SplatoonScript<T> 也必須在這裡認得
                                                // —— 否則繼承它的腳本會**靜默地完全不被載入**(編得過、檔案在、清單裡就是沒有它)。
                                                // 刻意不照抄上游的 t.BaseType.IsAssignableTo(typeof(SplatoonScript)):
                                                // 那會連「繼承自另一個腳本類別」的深層子類也一起註冊,是行為擴大。
                                                // 這裡維持精確比對,只多認一個泛型基底。
                                                var bt = t.BaseType;
                                                // 泛型基底的 BaseType 是封閉型別(FullName 帶 [[...]] 的型別引數),
                                                // 所以先取它的泛型定義再比對名字。
                                                var btd = bt != null && bt.IsGenericType ? bt.GetGenericTypeDefinition() : bt;
                                                // 這裡刻意沿用既有寫法用 FullName 字串比對而不是 typeof(...) ——
                                                // 腳本組件是載進外掛自己的 AssemblyLoadContext 的,用型別識別比對要賭
                                                // 兩邊解析到同一個 Splatoon 組件實例;比名字沒有這個賭注。
                                                var isScript = btd?.FullName == "Splatoon.SplatoonScripting.SplatoonScript"
                                                    || btd?.FullName == "Splatoon.SplatoonScripting.SplatoonScript`1";
                                                if(isScript)
                                                {
                                                    var instance = (SplatoonScript)assembly.CreateInstance(t.FullName);
                                                    instance.InternalData = new(result.path, instance)
                                                    {
                                                        Allowed = UpdateCompleted
                                                    };
                                                    var rewrite = false;
                                                    var previousVersion = 0u;
                                                    if(Scripts.TryGetFirst(z => z.InternalData.FullName == instance.InternalData.FullName, out var loadedScript))
                                                    {
                                                        DuoLog.Information($"Script {instance.InternalData.FullName} already loaded, replacing.");
                                                        previousVersion = loadedScript.Metadata?.Version ?? 0;
                                                        result.path = loadedScript.InternalData.Path;
                                                        var isOpen = loadedScript.InternalData.ConfigOpen;
                                                        loadedScript.Disable();
                                                        RemoveScripts(x => ReferenceEquals(loadedScript, x));
                                                        rewrite = true;
                                                        TabScripting.RequestOpen = loadedScript.InternalData.FullName;
                                                    }
                                                    AddScript(instance);
                                                    if(result.path == null)
                                                    {
                                                        var dir = Path.Combine(Svc.PluginInterface.GetPluginConfigDirectory(), "Scripts", instance.InternalData.Namespace);
                                                        if(!Directory.Exists(dir))
                                                        {
                                                            Directory.CreateDirectory(dir);
                                                        }
                                                        var newPath = Path.Combine(dir, $"{instance.InternalData.Name}.cs");
                                                        // 新安裝預設停用（使用者自己按啟用）；檔案已在＝不是新安裝，啟停狀態不動。
                                                        if(InstallDefaults.DisableIfNewInstall(P.Config.DisabledScripts, instance.InternalData.FullName, File.Exists(newPath)))
                                                        {
                                                            PluginLog.Information($"Script {instance.InternalData.FullName} newly installed, disabled by default");
                                                            Notify.Info("Script ?? was installed and is disabled by default. To use it, enable it in the script list.".Loc(instance.InternalData.Name.Replace("_", " ")));
                                                        }
                                                        instance.InternalData.Path = newPath;
                                                        WriteScriptFileIfChanged(newPath, result.code);
                                                        // 建構時 Path 還是 null，覆寫是對著相對路徑讀的；換成真路徑後要重讀，
                                                        // 否則刪掉再重裝時舊覆寫不會套用，下一次存檔還會把磁碟上的覆寫檔當成沒有而刪掉。
                                                        instance.InternalData.ReloadOverrides();
                                                        DuoLog.Debug($"Script installed to {newPath}");
                                                    }
                                                    else if(rewrite)
                                                    {
                                                        //DeleteFileToRecycleBin(result.path);
                                                        WriteScriptFileIfChanged(result.path, result.code);
                                                        instance.InternalData.Path = result.path;
                                                        instance.InternalData.ReloadOverrides();
                                                        DuoLog.Debug($"Script overwritten at {instance.InternalData.Path}");
                                                    }
                                                    try
                                                    {
                                                        instance.OnSetup();
                                                    }
                                                    catch(Exception e)
                                                    {
                                                        // 半套初始化的腳本不留在清單：否則下次換區會照樣 OnEnable。
                                                        instance.LogError(e, nameof(SplatoonScript.OnSetup));
                                                        RemoveScripts(x => ReferenceEquals(instance, x));
                                                        P.ScriptUpdateWindow.FailedScripts_Add(instance.InternalData.Path ?? queuedPath);
                                                        continue;
                                                    }
                                                    instance.Controller.ApplyOverrides();
                                                    if(previousVersion > 0)
                                                    {
                                                        instance.OnScriptUpdated(previousVersion);
                                                        P.ScriptUpdateWindow.UpdatedScripts_RemoveAll(x => x.InternalData.FullName == instance.InternalData.FullName);
                                                        P.ScriptUpdateWindow.UpdatedScripts_Add(instance);
                                                        PluginLog.Debug($"Detected version update for {instance}");
                                                    }
                                                    PluginLog.Debug($"Load success");
                                                    if(queuedPath != null) P.ScriptUpdateWindow.FailedScripts_Remove(queuedPath);
                                                    instance.UpdateState();
                                                }
                                            }
                                        }
                                        else
                                        {
                                            PluginLog.Fatal("Plugin was disposed during script loading");
                                            assemblyLoaded = true;
                                        }
                                    };
                                    Svc.Framework.RunOnFrameworkThread(loadOnFramework).Wait();
                                    if(!assemblyLoaded && fromCache)
                                    {
                                        // 快取壞檔（例如斷電後長度對、內容全 NUL）不會自己好：刪掉這組、當場重編一次。
                                        PluginLog.Warning($"Script cache {cacheFile} could not be loaded; deleting it and recompiling");
                                        DeleteCacheFiles(cacheFile, cacheFilePdb);
                                        fromCache = false;
                                        var data = Compiler.Compile(result.code, queuedPath == null ? "" : Path.GetFileNameWithoutExtension(queuedPath), queuedPath);
                                        code = data?.Assembly;
                                        pdb = data?.Pdb;
                                        if(code != null && pdb != null)
                                        {
                                            WriteCacheFile(cacheFile, code);
                                            WriteCacheFile(cacheFilePdb, pdb);
                                            Svc.Framework.RunOnFrameworkThread(loadOnFramework).Wait();
                                        }
                                        else
                                        {
                                            assemblyLoaded = true; // 編譯失敗：Compiler 已記入失敗清單
                                        }
                                    }
                                    if(!assemblyLoaded)
                                    {
                                        PluginLog.Error("Loading process ended with error");
                                        Svc.Framework.RunOnFrameworkThread(() =>
                                        {
                                            if(!IsShuttingDown) P.ScriptUpdateWindow.FailedScripts_Add(queuedPath);
                                        });
                                    }
                                }
                                else
                                {
                                    // 編譯失敗：Compiler.Compile 已用正確的路徑記入失敗清單，這裡不重複記。
                                    PluginLog.Error("Loading process ended with error");
                                }
                            }
                            catch(Exception e)
                            {
                                e.Log();
                            }
                            idleCount = 0;
                        }
                        else
                        {
                            //PluginLog.Verbose($"Script loading thread is idling, count {idleCount}");
                            idleCount++;
                            Thread.Sleep(10);
                        }
                    }
                    Volatile.Write(ref ThreadIsRunningFlag, 0);
                }
                catch(Exception e)
                {
                    e.Log();
                }
                Volatile.Write(ref ThreadIsRunningFlag, 0);
                PluginLog.Debug($"Compiler part of thread is finished");

                if(!UpdateCompleted)
                {
                    PluginLog.Debug($"Starting updating...");
                    try
                    {
                        BlockingBeginUpdate(true);
                    }
                    catch(Exception e)
                    {
                        e.Log();
                    }
                    PluginLog.Debug($"Update finished");
                }
                if(openUpdatePopup) OpenUpdatePopupIfNeeded();
            }).Start();
        }
    }

    /// <summary>關遊戲途中（或插件已卸載）：RunOnFrameworkThread 會就地執行，排進去的工作不該再碰插件狀態。</summary>
    private static bool IsShuttingDown => Svc.Framework.IsFrameworkUnloading || P == null || P.Disposed;

    /// <summary>內容相同就不寫：監看目錄涵蓋安裝目錄時，寫檔會再觸發一次重載，形成每秒一次的迴圈。</summary>
    private static void WriteScriptFileIfChanged(string path, string code)
    {
        if(File.Exists(path) && File.ReadAllText(path, Encoding.UTF8) == code) return;
        File.WriteAllText(path, code, Encoding.UTF8);
    }

    /// <summary>快取檔名是「md5-插件版號」：版號不是現行版的永遠不會再命中，啟動編譯執行緒時刪掉。</summary>
    private static void DeleteStaleCacheFiles(string dir)
    {
        try
        {
            var current = $"-{P.loader.splatoonVersion}";
            foreach(var f in Directory.EnumerateFiles(dir))
            {
                var ext = Path.GetExtension(f);
                var stale = ext == ".tmp"
                    || ((ext == ".bin" || ext == ".pdb") && !Path.GetFileNameWithoutExtension(f).EndsWith(current, StringComparison.Ordinal));
                if(!stale) continue;
                PluginLog.Debug($"Deleting stale script cache {f}");
                DeleteCacheFiles(f);
            }
        }
        catch(Exception e)
        {
            e.LogWarning();
        }
    }

    /// <summary>暫存檔→落盤→換名：斷電時不會留下長度對、內容全 NUL 的快取。</summary>
    private static void WriteCacheFile(string path, byte[] data)
    {
        var tmp = path + ".tmp";
        using(var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            fs.Write(data);
            fs.Flush(true);
        }
        File.Move(tmp, path, true);
    }

    private static void DeleteCacheFiles(params string[] paths)
    {
        foreach(var p in paths)
        {
            try
            {
                if(File.Exists(p)) File.Delete(p);
            }
            catch(Exception e)
            {
                e.LogWarning();
            }
        }
    }

    internal static void OpenUpdatePopupIfNeeded()
    {
        try
        {
            PluginLog.Information($"Script updates now finished {P.ScriptUpdateWindow.FailedScripts_Count()}/{P.ScriptUpdateWindow.UpdatedScripts_Count()}");
            if(P.ScriptUpdateWindow.FailedScripts_Count() > 0 || P.ScriptUpdateWindow.UpdatedScripts_Count() > 0)
            {
                P.ScriptUpdateWindow.Open();
            }
        }
        catch(Exception e)
        {
            e.Log();
        }
    }

    internal static void OnUpdate()
    {
        var tickCount = Environment.TickCount64;
        for(var i = 0; i < Scripts.Count; i++)
        {
            if(Scripts[i].IsEnabled)
            {
                var script = Scripts[i];
                try
                {
                    script.OnUpdate();
                }
                catch(Exception e) { Scripts[i].LogError(e, nameof(SplatoonScript.OnUpdate)); }
                if(tickCount > script.Controller.AutoResetAt)
                {
                    PluginLog.Debug($"Resetting script {script.InternalData.Name} because of timer");
                    OnReset(script);
                }
            }
        }
    }

    internal static void OnCombatStart()
    {
        for(var i = 0; i < Scripts.Count; i++)
        {
            if(Scripts[i].IsEnabled)
            {
                OnReset(i);
                try
                {
                    Scripts[i].OnCombatStart();
                }
                catch(Exception e) { Scripts[i].LogError(e, nameof(SplatoonScript.OnCombatStart)); }
            }
        }
    }

    internal static void OnCombatEnd()
    {
        for(var i = 0; i < Scripts.Count; i++)
        {
            if(Scripts[i].IsEnabled)
            {
                OnReset(i);
                try
                {
                    Scripts[i].OnCombatEnd();
                }
                catch(Exception e) { Scripts[i].LogError(e, nameof(SplatoonScript.OnCombatEnd)); }
            }
        }
    }

    internal static void OnReset(int i) => OnReset(Scripts[i]);

    internal static void OnReset(SplatoonScript script)
    {
        try
        {
            PluginLog.Debug($"OnReset called for script {script.InternalData.Name}");
            script.Controller.CancelSchedulers();
            script.OnReset();
            script.Controller.AutoResetAt = long.MaxValue;
        }
        catch(Exception e) { script.LogError(e, nameof(SplatoonScript.OnReset)); }
    }

    /// <summary>
    /// 手動重置（<c>/splatoon reset</c>）時對每個啟用中的腳本呼叫 <see cref="Controller.Reset"/>。
    /// 要在框架執行緒呼叫；某支腳本擲例外只記錄，不影響其他腳本。
    /// </summary>
    internal static void ResetEnabledScripts()
    {
        var scripts = Scripts;
        var count = 0;
        for(var i = 0; i < scripts.Count; i++)
        {
            var script = scripts[i];
            if(!script.IsEnabled) continue;
            count++;
            try
            {
                script.Controller.Reset();
            }
            catch(Exception e) { script.LogError(e, "Controller.Reset"); }
        }
        PluginLog.Information($"Manual reset: reset {count} enabled script(s)");
    }

    internal static void OnMapEffect(uint Position, ushort Param1, ushort Param2)
    {
        for(var i = 0; i < Scripts.Count; i++)
        {
            if(Scripts[i].IsEnabled)
            {
                try
                {
                    Scripts[i].OnMapEffect(Position, Param1, Param2);
                }
                catch(Exception e) { Scripts[i].LogError(e, nameof(SplatoonScript.OnMapEffect)); }
            }
        }
    }

    internal static void OnObjectEffect(uint Target, ushort Param1, ushort Param2)
    {
        for(var i = 0; i < Scripts.Count; i++)
        {
            if(Scripts[i].IsEnabled)
            {
                try
                {
                    Scripts[i].OnObjectEffect(Target, Param1, Param2);
                }
                catch(Exception e) { Scripts[i].LogError(e, nameof(SplatoonScript.OnObjectEffect)); }
            }
        }
        // 舊多載先派完再派上游那個 uint 多載。遊戲自己就是把這兩個引數當 16 位元讀的,
        // 零延伸不會遺失資訊(詳見 SplatoonScript 上該多載的註解)。
        OnObjectEffectWide(Target, Param1, Param2);
    }

    private static void OnObjectEffectWide(uint Target, uint Param1, uint Param2)
    {
        for(var i = 0; i < Scripts.Count; i++)
        {
            if(Scripts[i].IsEnabled)
            {
                try
                {
                    Scripts[i].OnObjectEffect(Target, Param1, Param2);
                }
                catch(Exception e) { Scripts[i].LogError(e, nameof(SplatoonScript.OnObjectEffect)); }
            }
        }
    }

    internal static void OnStartingCast(uint source, uint castId)
    {
        for(var i = 0; i < Scripts.Count; i++)
        {
            if(Scripts[i].IsEnabled)
            {
                try
                {
                    Scripts[i].OnStartingCast(source, castId);
                }
                catch(Exception e) { Scripts[i].LogError(e, nameof(SplatoonScript.OnStartingCast)); }
            }
        }
    }

    /// <summary>
    /// 施法開始事件的第二種多載，帶完整的施法資訊（招式類型、目標、詠唱長度、朝向、目標地點）。
    /// </summary>
    /// <remarks>
    /// 呼叫順序：<c>AttachedInfo.Tick</c> 一律先派這一支、再派上面的 <c>(uint, uint)</c> 那一支——
    /// 上游是 hook（早）→ 輪詢（晚），有腳本同時 override 兩者並靠先後順序區分來源，順序顛倒會改變它們的行為。
    /// </remarks>
    internal static unsafe void OnStartingCast(uint sourceId, global::Splatoon.Memory.PacketActorCast* packet)
    {
        for(var i = 0; i < Scripts.Count; i++)
        {
            if(Scripts[i].IsEnabled)
            {
                try
                {
                    Scripts[i].OnStartingCast(sourceId, packet);
                }
                catch(Exception e) { Scripts[i].LogError(e, nameof(SplatoonScript.OnStartingCast)); }
            }
        }
    }

    internal static void OnMessage(string Message)
    {
        for(var i = 0; i < Scripts.Count; i++)
        {
            if(Scripts[i].IsEnabled)
            {
                try
                {
                    Scripts[i].OnMessage(Message);
                }
                catch(Exception e) { Scripts[i].LogError(e, nameof(SplatoonScript.OnMessage)); }
            }
        }
    }

    internal static void OnVFXSpawn(uint target, string vfxPath)
    {
        for(var i = 0; i < Scripts.Count; i++)
        {
            if(Scripts[i].IsEnabled)
            {
                try
                {
                    Scripts[i].OnVFXSpawn(target, vfxPath);
                }
                catch(Exception e) { Scripts[i].LogError(e, nameof(SplatoonScript.OnVFXSpawn)); }
            }
        }
    }

    internal static void OnTetherCreate(uint source, uint target, uint data2, uint data3, uint data5)
    {
        for(var i = 0; i < Scripts.Count; i++)
        {
            if(Scripts[i].IsEnabled)
            {
                try
                {
                    Scripts[i].OnTetherCreate(source, target, data2, data3, data5);
                }
                catch(Exception e) { Scripts[i].LogError(e, nameof(SplatoonScript.OnTetherCreate)); }
            }
        }
    }

    internal static void OnTetherRemoval(uint source, uint data2, uint data3, uint data5)
    {
        for(var i = 0; i < Scripts.Count; i++)
        {
            if(Scripts[i].IsEnabled)
            {
                try
                {
                    Scripts[i].OnTetherRemoval(source, data2, data3, data5);
                }
                catch(Exception e) { Scripts[i].LogError(e, nameof(SplatoonScript.OnTetherRemoval)); }
            }
        }
    }

    internal static void OnDirectorUpdate(DirectorUpdateCategory category)
    {
        for(var i = 0; i < Scripts.Count; i++)
        {
            if(Scripts[i].IsEnabled)
            {
                if(category == DirectorUpdateCategory.Commence || category == DirectorUpdateCategory.Recommence || category == DirectorUpdateCategory.Wipe)
                {
                    OnReset(i);
                }
                try
                {
                    Scripts[i].OnDirectorUpdate(category);
                }
                catch(Exception e) { Scripts[i].LogError(e, nameof(SplatoonScript.OnDirectorUpdate)); }
            }
        }
    }

    /// <summary>
    /// 上游那個完整參數版的 director update 派送。
    /// 🔴 a8／a9 在台服 7.20 不存在,呼叫端一律補 0(詳見 SplatoonScript 上該多載的註解)。
    /// </summary>
    internal static void OnDirectorUpdate(nint directorPtr, uint targetId, DirectorUpdateCategory a3, uint a4, uint a5, int a6, int a7, int a8, int a9)
    {
        for(var i = 0; i < Scripts.Count; i++)
        {
            if(Scripts[i].IsEnabled)
            {
                try
                {
                    Scripts[i].OnDirectorUpdate(directorPtr, targetId, a3, a4, a5, a6, a7, a8, a9);
                }
                catch(Exception e) { Scripts[i].LogError(e, nameof(SplatoonScript.OnDirectorUpdate)); }
            }
        }
    }

    internal static void OnPhaseChange(int phase)
    {
        for(var i = 0; i < Scripts.Count; i++)
        {
            if(Scripts[i].IsEnabled)
            {
                try
                {
                    Scripts[i].OnPhaseChange(phase);
                }
                catch(Exception e) { Scripts[i].LogError(e, nameof(SplatoonScript.OnPhaseChange)); }
            }
        }
    }

    internal static void OnObjectCreation(nint newObjectPointer)
    {
        for(var i = 0; i < Scripts.Count; i++)
        {
            if(Scripts[i].IsEnabled)
            {
                try
                {
                    Scripts[i].OnObjectCreation(newObjectPointer);
                }
                catch(Exception e) { Scripts[i].LogError(e, nameof(SplatoonScript.OnObjectCreation)); }
            }
        }
    }

    internal static void OnActionEffect(uint ActionID, ushort animationID, ActionEffectType type, uint sourceID, ulong targetOID, uint damage)
    {
        for(var i = 0; i < Scripts.Count; i++)
        {
            if(Scripts[i].IsEnabled)
            {
                try
                {
                    Scripts[i].OnActionEffect(ActionID, animationID, type, sourceID, targetOID, damage);
                }
                catch(Exception e) { Scripts[i].LogError(e, nameof(SplatoonScript.OnActionEffect)); }
            }
        }
    }

    internal static void OnActorControl(uint sourceId, uint command, uint p1, uint p2, uint p3, uint p4, uint p5, uint p6, ulong targetId, byte replaying)
    {
        for(var i = 0; i < Scripts.Count; i++)
        {
            if(Scripts[i].IsEnabled)
            {
                try
                {
                    Scripts[i].OnActorControl(sourceId, command, p1, p2, p3, p4, p5, p6, targetId, replaying);
                }
                catch(Exception e) { Scripts[i].LogError(e, nameof(SplatoonScript.OnActorControl)); }
            }
        }
        // 舊多載先派完再派上游那個 12 參數多載,既有腳本的相對執行順序不變。
        // 🔴 台服 7.20 的 ActorControl 只有 10 個引數(詳見
        // SplatoonScript 上該多載的註解),所以 p7／p8 補 0、targetId／replaying 照真實值傳。
        OnActorControlWithP7P8(sourceId, command, p1, p2, p3, p4, p5, p6, 0, 0, targetId, replaying);
    }

    private static void OnActorControlWithP7P8(uint sourceId, uint command, uint p1, uint p2, uint p3, uint p4, uint p5, uint p6, uint p7, uint p8, ulong targetId, byte replaying)
    {
        for(var i = 0; i < Scripts.Count; i++)
        {
            if(Scripts[i].IsEnabled)
            {
                try
                {
                    Scripts[i].OnActorControl(sourceId, command, p1, p2, p3, p4, p5, p6, p7, p8, targetId, replaying);
                }
                catch(Exception e) { Scripts[i].LogError(e, nameof(SplatoonScript.OnActorControl)); }
            }
        }
    }

    internal static void OnActionEffectEvent(ActionEffectSet set)
    {
        for(var i = 0; i < Scripts.Count; i++)
        {
            if(Scripts[i].IsEnabled)
            {
                try
                {
                    Scripts[i].OnActionEffectEvent(set);
                }
                catch(Exception e) { Scripts[i].LogError(e, nameof(SplatoonScript.OnActionEffectEvent)); }
            }
        }
    }

    internal static void OnGainBuffEffect(uint sourceId, Status Status)
    {
        for(var i = 0; i < Scripts.Count; i++)
        {
            if(Scripts[i].IsEnabled)
            {
                try
                {
                    Scripts[i].OnGainBuffEffect(sourceId, Status);
                }
                catch(Exception e) { Scripts[i].LogError(e, nameof(SplatoonScript.OnGainBuffEffect)); }
            }
        }
    }

    internal static void OnRemoveBuffEffect(uint sourceId, Status Status)
    {
        for(var i = 0; i < Scripts.Count; i++)
        {
            if(Scripts[i].IsEnabled)
            {
                try
                {
                    Scripts[i].OnRemoveBuffEffect(sourceId, Status);
                }
                catch(Exception e) { Scripts[i].LogError(e, nameof(SplatoonScript.OnRemoveBuffEffect)); }
            }
        }
    }

    internal static void OnUpdateBuffEffect(uint sourceId, Status status)
    {
        for(var i = 0; i < Scripts.Count; i++)
        {
            if(Scripts[i].IsEnabled)
            {
                try
                {
                    Scripts[i].OnUpdateBuffEffect(sourceId, status);
                }
                catch(Exception e) { Scripts[i].LogError(e, nameof(SplatoonScript.OnUpdateBuffEffect)); }
            }
        }
    }

    internal static void TerritoryChanged()
    {
        for(var i = 0; i < Scripts.Count; i++)
        {
            var s = Scripts[i];
            try
            {
                s.UpdateState();
            }
            catch(Exception e) { s.LogError(e, nameof(UpdateState)); }
        }
    }

    internal static void UpdateState(this SplatoonScript s)
    {
        var territoryIsValid = s.ValidTerritories == null || (Svc.ClientState.IsLoggedIn && (s.ValidTerritories.Count == 0 || s.ValidTerritories.Contains(Svc.ClientState.TerritoryType)));
        if(territoryIsValid && !P.Config.DisabledScripts.Contains(s.InternalData.FullName))
        {
            if(!s.IsEnabled)
            {
                s.Enable();
            }
        }
        else if(s.IsEnabled)
        {
            s.Disable();
        }
    }

    internal static void Dispose()
    {
        for(var i = 0; i < Scripts.Count; i++)
        {
            try
            {
                Scripts[i].Disable();
            }
            catch(Exception e) { Scripts[i].LogError(e, nameof(SplatoonScript.Disable)); }
        }
        // 上游 446567f5 用 Svc.Framework.Run 包住;我方改用 RunOnFrameworkThread——
        // 已在 framework thread 時 inline 執行(正常卸載路徑行為不變),
        // 跨執行緒呼叫時才 marshal,避免 Run 一律延到下一 tick(可能落在卸載之後)。
        Svc.Framework.RunOnFrameworkThread(ClearScripts);
    }

    internal static void LogError(this SplatoonScript s, Exception e, string methodName)
    {
        PluginLog.Error($"[{s?.InternalData?.Name}] Exception in script {s?.InternalData?.FullName} while executing {methodName}:\n{e}");
    }

    [GeneratedRegex("namespace[\\s]+([a-z0-9_\\.]+)", RegexOptions.IgnoreCase, "en-US")]
    private static partial Regex NamespaceRegex();

    // 與 ScriptUpdateFileGenerator 同一條：\w 認得 Unicode 字元（類別名結尾是希臘字母的腳本）。
    [GeneratedRegex("([\\w\\.]+)\\s*:\\s*SplatoonScript", RegexOptions.IgnoreCase, "en-US")]
    private static partial Regex ClassRegex();
}