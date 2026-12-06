using Dalamud.Game;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.Text;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Plugin.Services;
using ECommons;
using ECommons.Automation.NeoTaskManager;
using ECommons.Configuration;
using ECommons.Events;
using ECommons.GameFunctions;
using ECommons.GameHelpers;
using ECommons.Hooks;
using ECommons.LanguageHelpers;
using ECommons.MathHelpers;
using ECommons.ObjectLifeTracker;
using ECommons.SimpleGui;
using ECommons.Singletons;
using ECommons.WindowsFormsReflector;
using Lumina.Excel.Sheets;
using NotificationMasterAPI;
using FXWindows = TerraFX.Interop.Windows.Windows;
using Splatoon.Gui;
using Splatoon.Gui.Priority;
using Splatoon.Gui.Scripting;
using Splatoon.Memory;
using Splatoon.Modules;
using Splatoon.RenderEngines.DirectX11;
using Splatoon.Serializables;
using Splatoon.SplatoonScripting;
using Splatoon.Structures;
using System.Net.Http;
using Colors = Splatoon.Utility.Colors;
using Localization = ECommons.LanguageHelpers.Localization;
using ObjectKind = Dalamud.Game.ClientState.Objects.Enums.ObjectKind;

namespace Splatoon;
public unsafe class Splatoon : IDalamudPlugin
{
    public const string DiscordURL = "https://discord.gg/Zzrcc8kmvy";
    public string Name => "Splatoon";
    public static Splatoon P;
    public const int MAX_CONFIGURABLE_CLIP_ZONES = 32;
    internal DirectX11Scene DrawingGui;
    internal CGui ConfigGui;
    internal Commands CommandManager;
    internal Configuration Config;
    internal Dictionary<ushort, TerritoryType> Zones;
    /// <summary>區域資料表讀取失敗時為 false，<see cref="Zones"/> 是空字典；此時不可依它刪改圖層的區域限制。</summary>
    internal bool ZonesAvailable;

    /// <summary>
    /// 錄影回放時要「以誰的視角」解算腳本。空字串＝用本機玩家。
    /// 一般遊玩時完全不參與判斷(見 <see cref="BasePlayer"/> 的第一個分支)。
    /// </summary>
    /// <remarks>
    /// 上游在設定介面裡提供了切換這個值的下拉選單;我方目前只補 API 面,沒有搬那段 UI,
    /// 所以這個值恆為 ""、<see cref="BasePlayer"/> 恆等於本機玩家 —— 與我方現行行為逐字相同。
    /// </remarks>
    public static string BasePlayerOverride = "";

    /// <summary>
    /// 腳本應該當成「我」的那個玩家。一般遊玩時就是本機玩家;
    /// 只有在**副本錄影回放**且使用者指定了 <see cref="BasePlayerOverride"/> 時才會換人。
    /// </summary>
    /// <remarks>
    /// 🔴 可能回 <c>null</c>(未登入/切區中),呼叫端要判空 —— 與 <c>Svc.Objects.LocalPlayer</c> 同語意。
    /// </remarks>
    public static IPlayerCharacter BasePlayer
    {
        get
        {
            if(!Svc.Condition[ConditionFlag.DutyRecorderPlayback])
            {
                return Svc.Objects.LocalPlayer;
            }
            if(BasePlayerOverride == "")
            {
                return Svc.Objects.LocalPlayer;
            }
            foreach(var x in Svc.Objects)
            {
                if(x is IPlayerCharacter pc && pc.GetNameWithWorld() == BasePlayerOverride)
                {
                    return pc;
                }
            }
            return Svc.Objects.LocalPlayer;
        }
    }

    internal long CombatStarted = 0;
    internal HashSet<Element> InjectedElements = [];
    //internal HashSet<(float x, float y, float z, float r, float angle)> draw = new HashSet<(float x, float y, float z, float r, float angle)>();
    internal bool prevMouseState = false;
    internal List<SearchInfo> SFind = [];
    internal ConcurrentQueue<System.Action> tickScheduler;
    internal List<DynamicElement> dynamicElements;
    internal HTTPServer HttpServer;
    internal bool prevCombatState = false;
    internal static Vector3? PlayerPosCache = null;
    //internal Profiling Profiler;
    internal Queue<string> ChatMessageQueue;
    internal HashSet<string> CurrentChatMessages = [];
    internal Element Clipboard = null;
    internal int dequeueConcurrency = 1;
    internal Dictionary<(string Name, uint EntityId, ulong GameObjectId, uint DataID, int ModelID, uint NPCID, uint NameID, ObjectKind type), ObjectInfo> loggedObjectList = [];
    internal bool LogObjects = false;
    internal bool DisableLineFix = false;
    private int phase = 1;
    internal int Phase { get => phase; set { phase = value; ScriptingProcessor.OnPhaseChange(value); } }
    internal int LayoutAmount = 0;
    internal int ElementAmount = 0;
    internal static string LimitGaugeResets = "";
    internal Loader loader;
    public static bool Init = false;
    public bool Loaded = false;
    public bool Disposed = false;
    internal static (Vector2 X, Vector2 Y) Transform = default;
    internal static Dictionary<string, nint> PlaceholderCache = [];
    internal static Dictionary<string, uint> NameNpcIDsAll = [];
    internal static Dictionary<string, uint> NameNpcIDs = [];
    internal MapEffectProcessor mapEffectProcessor;
    internal TetherProcessor TetherProcessor;
    internal ObjectEffectProcessor ObjectEffectProcessor;
    internal HttpClient HttpClient;
    internal PinnedElementEdit PinnedElementEditWindow;
    internal RenderableZoneSelector RenderableZoneSelector;
    internal ClipZoneSelector ClipZoneSelector;
    public NotificationMasterApi NotificationMasterApi;
    public Archive Archive;
    private ActorControlProcessor ActorControlProcessor;
    internal BuffEffectProcessor BuffEffectProcessor;
    internal LogWindow LogWindow;
    internal PriorityPopupWindow PriorityPopupWindow;
    internal ScriptUpdateWindow ScriptUpdateWindow;
    internal TaskManager TaskManager;
    internal bool ForceLoadDX11 = false;
    internal LinuxWarningPopup LinuxWarningPopup;
    internal uint FrameCounter = 1000;

    internal void Load(IDalamudPluginInterface pluginInterface)
    {
        if(Loaded)
        {
            PluginLog.Fatal("Splatoon is already loaded, could not load again...");
            return;
        }
        Loaded = true;
        ECommonsMain.Init(pluginInterface, this, Module.ObjectLife, Module.ObjectFunctions, Module.DalamudReflector);
        // 讓「呼叫了對方沒有的 IPC 方法」不再完全靜默。
        // ⚠️ 這也涵蓋 SplatoonScripts：腳本是執行期編譯進同一個 ALC，
        // 用的是同一份 ECommons.dll，所以 EzIPC 的靜態事件是同一個。
        EzIpcFailureLog.Enable();
        Svc.Commands.RemoveHandler("/loadsplatoon");
        EzConfig.Migrate<Configuration>();
        Config = EzConfig.Init<Configuration>() ?? new();
        Config.Initialize(this);
        ChatMessageQueue = new Queue<string>();
        //Profiler = new Profiling(this);
        CommandManager = new Commands(this);
        ZonesAvailable = LoadStep("區域資料表（圖層區域限制）", () => Zones = Svc.Data.GetExcelSheet<TerritoryType>().ToDictionary(row => (ushort)row.RowId, row => row));
        if(!ZonesAvailable) Zones = [];
        tickScheduler = new ConcurrentQueue<System.Action>();
        dynamicElements = [];
        SetupShutdownHttp(Config.UseHttpServer);

        ConfigGui = new CGui(this);
        EzConfigGui.Init(() => { });
        Svc.PluginInterface.UiBuilder.OpenConfigUi -= EzConfigGui.Open;
        PinnedElementEditWindow = new();
        EzConfigGui.WindowSystem.AddWindow(PinnedElementEditWindow);
        Camera.Init();
        Scene.Init();
        Svc.Chat.ChatMessage += OnChatMessage;
        Svc.Framework.Update += Tick;
        Svc.ClientState.TerritoryChanged += TerritoryChangedEvent;
        Svc.PluginInterface.UiBuilder.DisableUserUiHide = Config.ShowOnUiHide;
        // Tick 已訂閱：以下功能性步驟失敗只停用該功能、載入繼續，免得半套載入後每幀擲例外。
        LoadStep("極限槽清零換階段（LogMessage 2844）", () =>
        {
            var row = Svc.Data.GetExcelSheet<LogMessage>().GetRowOrDefault(2844) ?? throw new InvalidOperationException("LogMessage row 2844 not found");
            LimitGaugeResets = row.Text.ToString();
        });
        Task.Run(() => LoadStep("名稱查 NPC 編號（BNpcName）", BuildNpcNameDictionaries));
        LoadStep("直播偵測", StreamDetector.Start);
        LoadStep("施法／特效偵測", AttachedInfo.Init);
        LoadStep("戰鬥記錄", Logger.OnTerritoryChanged);
        Layout.DisplayConditions = [
            "Always shown".Loc(),
            "Only in combat".Loc(),
            "Only in instance".Loc(),
            "Only in combat AND instance".Loc(),
            "Only in combat OR instance".Loc(),
            "On trigger only".Loc(),
            "Outside of combat".Loc(),
            "Outside of instance".Loc(),
            "Outside of combat AND instance".Loc(),
            "Outside of combat OR instance".Loc()];
        Element.Init();
        LoadStep("場地效果偵測", () => mapEffectProcessor = new());
        LoadStep("連線偵測", () => TetherProcessor = new());
        LoadStep("物件效果偵測", () => ObjectEffectProcessor = new());
        LoadStep("副本進度偵測", () => DirectorUpdate.Init(DirectorUpdateProcessor.ProcessDirectorUpdate));
        LoadStep("技能效果偵測", () =>
        {
            ActionEffect.Init(ActionEffectProcessor.ProcessActionEffect);
            ActionEffect.ActionEffectEvent += ScriptingProcessor.OnActionEffectEvent;
        });
        ProperOnLogin.RegisterAvailable(delegate
        {
            ScriptingProcessor.TerritoryChanged();
        });
        Svc.ClientState.Logout += OnLogout;
        // 腳本黑名單／更新清單／腳本本體都在自家 repo,轉私有後要帶 Dalamud 設定裡的
        // GitHub 權杖才抓得到;非本 org 的來源(使用者自訂清單、上游倉庫)不會被加上權杖。
        // 呼叫端持有這個實例,由 Dispose() 釋放。
        HttpClient = pluginInterface.CreateGitHubHttpClient();
        HttpClient.Timeout = TimeSpan.FromSeconds(10);
        ObjectLife.OnObjectCreation = ScriptingProcessor.OnObjectCreation;
        //VFXManager = new();
        RenderableZoneSelector = new();
        EzConfigGui.WindowSystem.AddWindow(RenderableZoneSelector);
        ClipZoneSelector = new();
        EzConfigGui.WindowSystem.AddWindow(ClipZoneSelector);
        LoadStep("系統通知（NotificationMaster）", () => NotificationMasterApi = new(pluginInterface));
        LoadStep("服務容器", () => SingletonServiceManager.Initialize(typeof(S)));
        if(S.RenderManager == null) PluginLog.Error("[Splatoon] 繪圖服務沒有建立，圖層與腳本都不會畫出來（原因見上方例外）");
        // 失敗時 Archive 留 null：封存功能停用，且絕不拿空白封存蓋掉使用者讀不進來的檔。
        LoadStep("封存（Archive.json）", () => Archive = EzConfig.LoadConfiguration<Archive>("Archive.json"));
        LoadStep("ActorControl 偵測", () => ActorControlProcessor = new ActorControlProcessor());
        LoadStep("狀態效果偵測", () => BuffEffectProcessor = new());
        LogWindow = new();
        EzConfigGui.WindowSystem.AddWindow(LogWindow);
        PriorityPopupWindow = new();
        EzConfigGui.WindowSystem.AddWindow(PriorityPopupWindow);
        ScriptUpdateWindow = new();
        EzConfigGui.WindowSystem.AddWindow(ScriptUpdateWindow);
        LinuxWarningPopup = new();
        EzConfigGui.WindowSystem.AddWindow(LinuxWarningPopup);
        TaskManager = new(new(showDebug: true));
        ScriptingProcessor.TerritoryChanged();
        ScriptingProcessor.ReloadAll();
        Init = true;
        SplatoonIPC.Init();
    }

    /// <summary>
    /// 失敗只停用該功能的一個載入步驟：擲例外記一次 <c>PluginLog.Error</c> 並回 <see langword="false"/>，載入繼續。
    /// 設定、視窗、腳本處理器等其餘步驟不包，失敗照舊中止載入（Tick 對缺的依賴判空）。
    /// </summary>
    private static bool LoadStep(string feature, System.Action step)
    {
        try
        {
            step();
            return true;
        }
        catch(Exception e)
        {
            PluginLog.Error($"[Splatoon] 載入「{feature}」失敗，此功能停用，其餘照常：{e}");
            return false;
        }
    }

    // 只走一張表：本 fork 的 Lumina 丟掉 GetExcelSheet 的語言參數，逐語言各取一次拿到的都是同一張
    // client 語言表，多走幾趟結果逐鍵相同（splatoon_bnpcname_dict_probe）。
    private static void BuildNpcNameDictionaries()
    {
        var dict = new Dictionary<string, uint>();
        var dictAll = new Dictionary<string, uint>();
        var sheet = Svc.Data.GetExcelSheet<BNpcName>();
        foreach(var x in sheet)
        {
            if(x.Singular != "")
            {
                var n = x.Singular.ToString().ToLower();
                dictAll[n] = x.RowId;
                dict[n] = x.RowId;
            }
        }
        var bNames = new HashSet<string>();
        foreach(var x in sheet)
        {
            var n = x.Singular.ToString().ToLower();
            if(bNames.Contains(n))
            {
                dict[n] = 0;
            }
            else
            {
                bNames.Add(n);
            }
        }
        NameNpcIDs = dict.Where(x => x.Value != 0).ToDictionary(x => x.Key, x => x.Value);
        NameNpcIDsAll = dictAll;
    }

    public void Dispose()
    {
        Disposed = true;
        Safe(delegate
        {
            // Load() 成功時已經把這個指令移掉了(見 Load 裡同一行)。卸載時再移一次,
            // Dalamud 的 plugin-scoped CommandManager 會寫一行 ERR「Command X not found.」的假錯誤。
            // 先問實際狀態再移(而不是靠 Loaded 旗標),Load() 中途拋例外的路徑也照樣涵蓋。
            if(Svc.Commands.Commands.ContainsKey("/loadsplatoon"))
            {
                Svc.Commands.RemoveHandler("/loadsplatoon");
            }

            Svc.PluginInterface.UiBuilder.Draw -= loader.Draw;
        });
        if(!Loaded)
        {
            P = null;
            return;
        }
        Safe(SplatoonIPC.Dispose);
        Loaded = false;
        Init = false;
        Safe(delegate { Config.Save(); });
        Safe(delegate { SetupShutdownHttp(false); });
        Safe(() => SaveArchive());
        Safe(ConfigGui.Dispose);
        Safe(CommandManager.Dispose);
        Safe(delegate
        {
            Svc.ClientState.TerritoryChanged -= TerritoryChangedEvent;
            Svc.Framework.Update -= Tick;
            Svc.Chat.ChatMessage -= OnChatMessage;
            Svc.ClientState.Logout -= OnLogout;
        });
        // 這幾個在 Load 裡失敗只停用該功能，可能是 null。
        Safe(() => mapEffectProcessor?.Dispose());
        Safe(() => TetherProcessor?.Dispose());
        Safe(() => ObjectEffectProcessor?.Dispose());
        Safe(AttachedInfo.Dispose);
        Safe(ScriptingProcessor.Dispose);
        // 持有 GitHub 權杖的 handler 不要活過外掛本身。背景下載執行緒此刻若還在飛,
        // 它會拿到 ObjectDisposedException,而各條下載路徑本來就各自有 catch。
        Safe(() => HttpClient?.Dispose());
        Safe(() => BuffEffectProcessor?.Dispose());
        // 開著戰鬥記錄時 SimpleLogger 的前景執行緒會一直卡在 Take()，連帶留住整份舊版組件。
        Safe(Logger.EndLogging);
        Safe(EzIpcFailureLog.Disable);
        ECommonsMain.Dispose();
        P = null;
        //Svc.Chat.Print("Disposing");
    }

    public void SaveArchive()
    {
        Archive?.SaveConfiguration("Archive.json");
    }

    public Splatoon(IDalamudPluginInterface pluginInterface)
    {
        P = this;
        Svc.Init(pluginInterface);
#if CUSTOMCS
        PluginLog.Warning($"Using custom FFXIVClientStructs");
        var gameVersion = DalamudReflector.TryGetDalamudStartInfo(out var ver) ? ver.GameVersion.ToString() : "unknown";
        InteropGenerator.Runtime.Resolver.GetInstance.Setup(Svc.SigScanner.SearchBase, gameVersion, new(Svc.PluginInterface.ConfigDirectory.FullName + "/cs.json"));
        FFXIVClientStructs.Interop.Generated.Addresses.Register();
        InteropGenerator.Runtime.Resolver.GetInstance.Resolve();
#endif
        var cfg = EzConfig.LoadConfiguration<Configuration>(EzConfig.DefaultConfigurationFileName);
        Localization.Init(cfg.PluginLanguage ?? "ChineseTraditional"); // TC fork: default to zh-TW when no language is explicitly selected
        loader = new Loader(this);
    }

    internal static void OnLogout(int a, int b)
    {
        ScriptingProcessor.TerritoryChanged();
    }

    public void AddDynamicElements(string name, Element[] elements, long[] destroyConditions)
    {
        dynamicElements.Add(new()
        {
            Name = name,
            Elements = elements,
            DestroyTime = destroyConditions,
            Layouts = Array.Empty<Layout>()
        });
    }

    public void RemoveDynamicElements(string name)
    {
        dynamicElements.RemoveAll(x => x.Name == name);
    }

    internal static readonly string[] InvalidSymbols = { "", "", "", "“", "”", "" };
    // 文字裡沒有任何一個符號的首字也沒有換行時，RemoveSymbols＋換行替換必定原樣返回，可以直接附加。
    // 清單裡有空字串／null 時捷徑整個停用（原式子會擲例外，要照舊擲），而且型別初始化不能因此失敗。
    private static readonly bool ChatTextFastPath = InvalidSymbols.All(x => !string.IsNullOrEmpty(x));
    private static readonly System.Buffers.SearchValues<char> ChatTextEditChars = System.Buffers.SearchValues.Create([.. InvalidSymbols.Where(x => !string.IsNullOrEmpty(x)).Select(x => x[0]), '\n']);
    // 每個符號都是單一字元且不是換行時，逐一 Replace 再換掉換行＝逐字刪符號、換行改空白，可以直接寫進 StringBuilder。
    private static readonly bool ChatTextCharFilter = InvalidSymbols.All(x => x is { Length: 1 } && x[0] != '\n');
    // 用 Interlocked 取走／放回而不是 [ThreadStatic]：處理器不保證只在框架執行緒進來，插件 TLS 在熱重載後有風險。
    private static StringBuilder ChatTextBuilder;

    internal void OnChatMessage(XivChatType type, int timestamp, ref SeString sender, ref SeString message, ref bool isHandled)
    {
        var inttype = (int)type;
        if(inttype == 2105 && LimitGaugeResets.Length > 0 && LimitGaugeResets.Equals(message.ToString()))
        {
            Phase++;
            CombatStarted = Environment.TickCount64;
        }
        if(!IsNormalChatType(type))
        {
            var m = BuildChatText(message);
            ChatMessageQueue.Enqueue(m);
            if(P.Config.Logging && Array.IndexOf(Utils.BlacklistedMessages, (uint)type) < 0)
            {
                Logger.Log($"[{type}] {m}");
            }
            if(inttype is 10283 or 12331 or 68)
            {
                LogWindow.Log($"[{type}] {m}");
            }
        }
    }

    // 不用 ECommons 的 EqualsAny：它對列舉每比一個元素裝箱兩次（非一般頻道的訊息每則約 1.4 KB）。
    private static bool IsNormalChatType(XivChatType type)
    {
        var types = ECommons.Constants.NormalChatTypes;
        for(var i = 0; i < types.Length; i++)
        {
            if(types[i] == type) return true;
        }
        return false;
    }

    private static string BuildChatText(SeString message)
    {
        var sb = System.Threading.Interlocked.Exchange(ref ChatTextBuilder, null) ?? new StringBuilder();
        sb.Clear();
        var payloads = message.Payloads;
        for(var i = 0; i < payloads.Count; i++)
        {
            if(payloads[i] is ITextProvider tp)
            {
                var text = tp.Text;
                // null 也走原本的式子：照舊在 RemoveSymbols 擲例外，不默默變成空字串。
                if(!ChatTextFastPath || text == null) sb.Append(text.RemoveSymbols(InvalidSymbols).Replace("\n", " "));
                else if(!text.AsSpan().ContainsAny(ChatTextEditChars)) sb.Append(text);
                else if(ChatTextCharFilter) AppendWithoutSymbols(sb, text);
                else sb.Append(text.RemoveSymbols(InvalidSymbols).Replace("\n", " "));
            }
        }
        var result = sb.ToString();
        if(sb.Capacity <= 1024) System.Threading.Volatile.Write(ref ChatTextBuilder, sb);
        return result;
    }

    // 只在 ChatTextCharFilter 成立時呼叫：此時 ChatTextEditChars 裡換行以外的字元全是要刪的符號。
    private static void AppendWithoutSymbols(StringBuilder sb, string text)
    {
        var span = text.AsSpan();
        int i;
        while((i = span.IndexOfAny(ChatTextEditChars)) >= 0)
        {
            sb.Append(span[..i]);
            if(span[i] == '\n') sb.Append(' ');
            span = span[(i + 1)..];
        }
        sb.Append(span);
    }

    internal void SetupShutdownHttp(bool enable)
    {
        if(enable)
        {
            if(HttpServer == null)
            {
                try
                {
                    HttpServer = new HTTPServer(this);
                }
                catch(Exception e)
                {
                    Log("Critical error occurred while starting HTTP server.".Loc(), true);
                    Log(e.Message, true);
                    Log(e.ToStringFull());
                    HttpServer = null;
                }
            }
        }
        else
        {
            if(HttpServer != null)
            {
                HttpServer.Dispose();
                HttpServer = null;
            }
        }
    }

    internal void TerritoryChangedEvent(ushort e)
    {
        PriorityPopupWindow.IsOpen = false;
        PriorityPopupWindow.Open(false);
        Phase = 1;
        if(SFind.Count > 0 && !P.Config.NoFindReset)
        {
            SFind.Clear();
            Notify.Info("Search stopped".Loc());
        }
        for(var i = dynamicElements.Count - 1; i >= 0; i--)
        {
            var de = dynamicElements[i];
            foreach(var l in de.Layouts)
            {
                ResetLayoutOnTerritoryChange(l);
            }
            foreach(var dt in de.DestroyTime)
            {
                if(dt == (long)DestroyCondition.TERRITORY_CHANGE)
                {
                    dynamicElements.RemoveAt(i);
                    // 🔴 移除之後必須離開內層迴圈：DestroyTime 可以含多筆，
                    // 同一個 i 被 RemoveAt 兩次時，i 是最後一格就擲 ArgumentOutOfRangeException，
                    // 否則會默默刪掉本來還活著的另一個元素。
                    break;
                }
            }
        }
        foreach(var l in Config.LayoutsL)
        {
            ResetLayoutOnTerritoryChange(l);
        }
        ScriptingProcessor.Scripts.Each(x => x.Controller.Layouts.Values.Each(ResetLayoutOnTerritoryChange));
        AttachedInfo.VFXInfos.Clear();
        Logger.OnTerritoryChanged();
        ScriptingProcessor.TerritoryChanged();
        S.InfoBar?.Update(true);
    }

    private static void ResetLayoutOnTerritoryChange(Layout l) => ResetLayout(l, combatEnd: false);
    private static void ResetLayoutOnCombatEnd(Layout l) => ResetLayout(l, combatEnd: true);

    /// <summary>換區看 ResetOnTChange／FreezeResetTerr，戰鬥結束看 ResetOnCombatExit／FreezeResetCombat。</summary>
    private static void ResetLayout(Layout l, bool combatEnd)
    {
        if(l.UseTriggers)
        {
            foreach(var t in l.Triggers)
            {
                if(combatEnd ? t.ResetOnCombatExit : t.ResetOnTChange)
                {
                    t.FiredState = 0;
                    l.TriggerCondition = 0;
                    t.Disabled = false;
                    t.EnableAt.Clear();
                    t.DisableAt.Clear();
                }
            }
        }
        if(l.Freezing && (combatEnd ? l.FreezeResetCombat : l.FreezeResetTerr))
        {
            l.FreezeInfo = new();
        }
    }


    internal void Tick(IFramework framework)
    {
        try
        {
            FrameCounter++;
            PlaceholderCache.Clear();
            LayoutAmount = 0;
            ElementAmount = 0;
            if(LogObjects && Svc.Objects.LocalPlayer != null)
            {
                foreach(var t in Svc.Objects)
                {
                    var ischar = t is ICharacter;
                    var obj = (t.Name.ToString(), t.EntityId, (ulong)t.Struct()->GetGameObjectId(), t.BaseId, ischar ? ((ICharacter)t).Struct()->ModelContainer.ModelCharaId : 0, t.Struct()->GetNameId(), ischar ? ((ICharacter)t).NameId : 0, t.ObjectKind);
                    loggedObjectList.TryAdd(obj, new ObjectInfo());
                    loggedObjectList[obj].ExistenceTicks++;
                    loggedObjectList[obj].IsChar = ischar;
                    if(ischar)
                    {
                        loggedObjectList[obj].Targetable = t.Struct()->GetIsTargetable();
                        loggedObjectList[obj].Visible = ((ICharacter)t).IsCharacterVisible();
                        if(loggedObjectList[obj].Targetable) loggedObjectList[obj].TargetableTicks++;
                        if(loggedObjectList[obj].Visible) loggedObjectList[obj].VisibleTicks++;
                    }
                    else
                    {
                        loggedObjectList[obj].Targetable = t.Struct()->GetIsTargetable();
                        if(loggedObjectList[obj].Targetable) loggedObjectList[obj].TargetableTicks++;
                    }
                    loggedObjectList[obj].Distance = Vector3.Distance(Svc.Objects.LocalPlayer.Position, t.Position);
                    loggedObjectList[obj].HitboxRadius = t.HitboxRadius;
                    loggedObjectList[obj].Life = t.GetLifeTimeSeconds();
                }
            }
            while(tickScheduler.TryDequeue(out var action))
            {
                action.Invoke();
            }
            PlayerPosCache = null;
            S.RenderManager?.ClearDisplayObjects();
            if(Svc.Objects.LocalPlayer != null)
            {
                PhaseUpdater.UpdatePhaseIfNeeded();
                if(ChatMessageQueue.Count > 5 * dequeueConcurrency)
                {
                    dequeueConcurrency++;
                    //InternalLog.Debug($"Too many queued messages ({ChatMessageQueue.Count}); concurrency increased to {dequeueConcurrency}");
                }
                for(var i = 0; i < dequeueConcurrency; i++)
                {
                    if(ChatMessageQueue.TryDequeue(out var ccm))
                    {
                        InternalLog.Verbose("Message: " + ccm);
                        CurrentChatMessages.Add(ccm);
                        ScriptingProcessor.OnMessage(ccm);
                    }
                    else
                    {
                        break;
                    }
                }
                //if (CurrentChatMessages.Count > 0) PluginLog.Verbose($"Messages dequeued: {CurrentChatMessages.Count}");
                var pl = Svc.Objects.LocalPlayer;
                if(Svc.Objects.LocalPlayer.Address == nint.Zero)
                {
                    Log("Pointer to LocalPlayer.Address is zero");
                    return;
                }

                if(Svc.Condition[ConditionFlag.InCombat])
                {
                    if(CombatStarted == 0)
                    {
                        CombatStarted = Environment.TickCount64;
                        Log("Combat started event");
                        ScriptingProcessor.OnCombatStart();
                    }
                }
                else
                {
                    if(CombatStarted != 0)
                    {
                        CombatStarted = 0;
                        Log("Combat ended event");
                        ScriptingProcessor.OnCombatEnd();
                        AttachedInfo.VFXInfos.Clear();
                        foreach(var l in Config.LayoutsL)
                        {
                            ResetLayoutOnCombatEnd(l);
                        }
                        foreach(var de in dynamicElements)
                        {
                            foreach(var l in de.Layouts)
                            {
                                ResetLayoutOnCombatEnd(l);
                            }
                        }
                        ScriptingProcessor.Scripts.Each(x => x.Controller.Layouts.Values.Each(ResetLayoutOnCombatEnd));
                    }
                }

                //if (CamAngleY > Config.maxcamY) return;

                // 繪圖服務沒建起來（載入時已記 Error）：只跳過圖層與元素處理，聊天、戰鬥事件與腳本照跑，不每幀擲 NRE。
                if(S.RenderManager != null)
                {
                    LayoutUtils.BeginObjectNameCache();
                    if(PinnedElementEditWindow.Script != null && PinnedElementEditWindow.EditingElement != null && !PinnedElementEditWindow.Script.InternalData.UnconditionalDraw)
                    {
                        S.RenderManager.GetRenderer(PinnedElementEditWindow.EditingElement).ProcessElement(PinnedElementEditWindow.EditingElement, null, true);
                    }

                    if(SFind.Count > 0)
                    {
                        foreach(var obj in SFind)
                        {
                            var col = GradientColor.Get(Colors.Red.ToVector4(), Colors.Yellow.ToVector4(), 750);
                            var findEl = new Element(obj.Coords == null ? 1 : 0)
                            {
                                Filled = false,
                                thicc = 3f,
                                radius = 0f,
                                refActorName = obj.Name,
                                refActorObjectID = obj.ObjectID,
                                refActorComparisonType = obj.SearchAttribute,
                                overlayText = obj.Coords == null ? "$NAME" : "",
                                overlayVOffset = 1.7f,
                                overlayPlaceholders = true,
                                overlayTextColor = col.ToUint(),
                                color = col.ToUint(),
                                includeHitbox = true,
                                onlyTargetable = !obj.IncludeUntargetable,
                                tether = Config.TetherOnFind,
                            };
                            if(obj.Coords != null) findEl.SetRefPosition(obj.Coords.Value);
                            S.RenderManager.GetRenderer(findEl).ProcessElement(findEl);
                        }
                    }

                    ProcessS2W();

                    foreach(var i in Config.LayoutsL)
                    {
                        ProcessLayoutGuarded(i);
                    }

                    // 刻意不用 Each＋lambda：那樣每幀至少配一個委派，有腳本時每支再多閉包與裝箱的列舉器。
                    // 順序、兩趟各自讀一次腳本清單、例外直接往外傳都與 Each 版相同。
                    var scripts = ScriptingProcessor.Scripts;
                    for(var si = 0; si < scripts.Count; si++)
                    {
                        var x = scripts[si];
                        if(x.IsEnabled)
                        {
                            try
                            {
                                foreach(var l in x.Controller.Layouts.Values) ProcessLayoutGuarded(l);
                            }
                            catch(Exception e)
                            {
                                ReportGuardedError("腳本", x.InternalData.FullName, e);
                            }
                        }
                    }
                    scripts = ScriptingProcessor.Scripts;
                    for(var si = 0; si < scripts.Count; si++)
                    {
                        var x = scripts[si];
                        if(x.IsEnabled || x.InternalData.UnconditionalDraw)
                        {
                            try
                            {
                                foreach(var z in x.Controller.Elements)
                                {
                                    S.RenderManager.GetRenderer(z.Value).ProcessElement(z.Value, null, x.InternalData.UnconditionalDraw && x.InternalData.UnconditionalDrawElements.Contains(z.Key));
                                }
                            }
                            catch(Exception e)
                            {
                                ReportGuardedError("腳本", x.InternalData.FullName, e);
                            }
                        }
                    }
                    foreach(var e in InjectedElements)
                    {
                        S.RenderManager.GetRenderer(e).ProcessElement(e);
                        //PluginLog.Information("Processing type " + e.type + JsonConvert.SerializeObject(e, Formatting.Indented));
                    }
                    InjectedElements.Clear();

                    for(var i = dynamicElements.Count - 1; i >= 0; i--)
                    {
                        var de = dynamicElements[i];

                        // 🔴 內層 foreach 只負責判定，移除與跳過由外層做。DestroyTime 是 long[]、可以含多筆：
                        // 在內層直接 RemoveAt(i) 時，同一幀有兩個銷毀條件成立就會對同一個 i 移除兩次 ——
                        // i 是最後一格擲 ArgumentOutOfRangeException，否則默默刪掉本來還活著的另一個元素。
                        // 這裡擲例外＝該幀剩下的圖層處理全部跳過（腳本更新在另一段 try，照跑）。
                        var destroyed = false;
                        foreach(var dt in de.DestroyTime)
                        {
                            if(dt == (long)DestroyCondition.COMBAT_EXIT)
                            {
                                if(!Svc.Condition[ConditionFlag.InCombat] && prevCombatState)
                                {
                                    destroyed = true;
                                    break;
                                }
                            }
                            else if(dt > 0)
                            {
                                if(Environment.TickCount64 > dt)
                                {
                                    destroyed = true;
                                    break;
                                }
                            }
                        }
                        if(destroyed)
                        {
                            dynamicElements.RemoveAt(i);
                            continue;
                        }
                        foreach(var l in de.Layouts)
                        {
                            ProcessLayoutGuarded(l);
                        }
                        foreach(var e in de.Elements)
                        {
                            S.RenderManager.GetRenderer(e).ProcessElement(e);
                        }
                    }
                    LayoutUtils.EndObjectNameCache();
                }
            }
            else
            {
            }
        }
        catch(Exception e)
        {
            Log("Caught exception: " + e.Message);
            Log(e.ToStringFull());
            ReportTickError("圖層處理", e);
        }
        finally
        {
            LayoutUtils.EndObjectNameCache();
        }
        // 分兩段：圖層處理擲例外不再讓所有腳本整幀停擺。上一段提早 return（LocalPlayer 位址為 0）照舊整幀略過。
        try
        {
            prevCombatState = Svc.Condition[ConditionFlag.InCombat];
            CurrentChatMessages.Clear();
            BuffEffectProcessor?.ActorEffectUpdate();
            ScriptingProcessor.OnUpdate();
            CapturedPositions.Clear();
        }
        catch(Exception e)
        {
            Log("Caught exception: " + e.Message);
            Log(e.ToStringFull());
            ReportTickError("腳本更新", e);
        }
    }

    private readonly HashSet<string> reportedTickErrors = [];
    private readonly object reportedTickErrorsLock = new();
    private const int MaxReportedTickErrors = 64;

    /// <summary>同一例外通常每幀重擲 ⇒ 同段＋型別＋訊息＋堆疊只記一次 <c>PluginLog.Error</c>；種類數有上限。</summary>
    private void ReportTickError(string stage, Exception e)
    {
        var key = $"{stage}|{e.GetType().FullName}|{e.Message}|{e.StackTrace}";
        lock(reportedTickErrorsLock)
        {
            if(reportedTickErrors.Count >= MaxReportedTickErrors || !reportedTickErrors.Add(key)) return;
        }
        PluginLog.Error($"[Splatoon] Tick（{stage}）擲例外，同一錯誤之後不再重記：{e.ToStringFull()}");
    }

    private readonly HashSet<string> reportedGuardedErrors = [];
    private const int MaxReportedGuardedErrors = 64;

    /// <summary>單一圖層／腳本擲例外只略過它自己；同一來源＋例外型別只記一次，種類數有上限。</summary>
    private void ReportGuardedError(string kind, string name, Exception e)
    {
        var key = $"{kind}|{name}|{e.GetType().FullName}";
        lock(reportedTickErrorsLock)
        {
            if(reportedGuardedErrors.Count >= MaxReportedGuardedErrors || !reportedGuardedErrors.Add(key)) return;
        }
        PluginLog.Error($"[Splatoon] {kind}「{name}」處理時擲例外，已略過它、其他照常；同一錯誤之後不再重記：{e.ToStringFull()}");
    }

    private void ProcessLayoutGuarded(Layout l)
    {
        try
        {
            ProcessLayout(l);
        }
        catch(Exception e)
        {
            ReportGuardedError("圖層", l?.Name, e);
        }
    }

    internal void ProcessLayout(Layout l)
    {
        l.ConditionalStatus = null;
        if(LayoutUtils.IsLayoutVisible(l))
        {
            LayoutAmount++;
            if(l.Freezing)
            {
                if(l.FreezeInfo.CanDisplay())
                {
                    S.RenderManager.StoreDisplayObjects();
                    // finally：中途擲例外時不還原，之後的圖層會畫進凍結用的暫存清單、本幀先前的物件全丟。
                    try
                    {
                        ProcessElementsOfLayout(l);
                        var union = S.RenderManager.GetUnifiedDisplayObjects();
                        if(union.Count > 0)
                        {
                            l.FreezeInfo.States.Add(new()
                            {
                                Objects = union,
                                ShowUntil = Environment.TickCount64 + (int)(l.FreezeFor * 1000f),
                                ShowAt = Environment.TickCount64 + (int)(l.FreezeDisplayDelay * 1000f)
                            });
                            l.FreezeInfo.AllowRefreezeAt = Environment.TickCount64 + Math.Max(100, (int)(l.IntervalBetweenFreezes * 1000f));
                        }
                    }
                    finally
                    {
                        S.RenderManager.RestoreDisplayObjects();
                    }
                }
            }
            else
            {
                ProcessElementsOfLayout(l);
            }
        }
        for(var i = l.FreezeInfo.States.Count - 1; i >= 0; i--)
        {
            var x = l.FreezeInfo.States[i];
            if(x.IsActive())
            {
                S.RenderManager.InjectDisplayObjects(x.Objects);
            }
            else
            {
                if(x.IsExpired())
                {
                    l.FreezeInfo.States.RemoveAt(i);
                }
            }
        }
    }

    internal static Dictionary<string, Dictionary<string, List<Vector3>>> CapturedPositions = [];

    internal static void ProcessElementsOfLayout(Layout l)
    {
        var elementCollection = l.GetElementsWithSubconfiguration();
        for(var i = 0; i < elementCollection.Count; i++)
        {
            var element = elementCollection[i];
            if(element.Conditional && element.ConditionalReset) l.ConditionalStatus = null;
            var shouldSkip = l.ConditionalStatus == false && (l.ConditionalAnd || (!l.ConditionalAnd && l.ConditionalStatus == false && !element.Conditional));
            if(shouldSkip) continue;
            var result = S.RenderManager.GetRenderer(element).ProcessElement(element, l);
            if(result)
            {
                l.LastDisplayFrame = P.FrameCounter;
                element.LastDisplayFrame = P.FrameCounter;
            }
            if(element.Enabled && element.Conditional)
            {
                var correctedResult = element.ConditionalInvert ? !result : result;
                if(l.ConditionalStatus == null)
                {
                    l.ConditionalStatus = correctedResult;
                }
                else
                {
                    if(l.ConditionalAnd)
                    {
                        if(!correctedResult)
                        {
                            l.ConditionalStatus = false;
                        }
                    }
                    else
                    {
                        if(correctedResult)
                        {
                            l.ConditionalStatus = true;
                        }
                    }
                }
            }
        }
    }

    internal S2WInfo s2wInfo;

    public void BeginS2W(object cls, string x, string y, string z)
    {
        s2wInfo = new(cls, x, y, z);
    }

    internal void ProcessS2W()
    {
        if(s2wInfo != null)
        {
            var lmbdown = Bitmask.IsBitSet(FXWindows.GetKeyState(0x01), 15);
            var mousePos = ImGui.GetIO().MousePos;
            if(Svc.GameGui.ScreenToWorld(new Vector2(mousePos.X, mousePos.Y), out var worldPos, Config.maxdistance * 5))
            {
                if(IsKeyPressed(Keys.LShiftKey) || IsKeyPressed(Keys.RShiftKey))
                {
                    s2wInfo.Apply(MathF.Round(worldPos.X), MathF.Round(worldPos.Z), MathF.Round(worldPos.Y));
                }
                else
                {
                    s2wInfo.Apply(worldPos.X, worldPos.Z, worldPos.Y);
                }
            }
            if(!lmbdown && prevMouseState)
            {
                s2wInfo = null;
            }
            prevMouseState = lmbdown;
            if(Environment.TickCount64 % 500 < 250 && s2wInfo != null)
            {
                var coords = s2wInfo.GetValues();
                var x = coords.x;
                var y = coords.y;
                var z = coords.z;
                S.RenderManager.GetRenderer().AddLine(x + 2f, y + 2f, z, x - 2f, y - 2f, z, 2f, Colors.Red);
                S.RenderManager.GetRenderer().AddLine(x - 2f, y + 2f, z, x + 2f, y - 2f, z, 2f, Colors.Red);
            }
        }
    }

    public void InjectElement(Element e)
    {
        InjectedElements.Add(e);
    }

    internal void Log(string s, bool tochat = false, ushort? chatColor = null)
    {
        if(tochat)
        {
            Svc.Chat.Print(s.Split("\n")[0], messageTag: "Splatoon", tagColor: chatColor);
        }
        InternalLog.Information(s);
    }
}
