#nullable enable
using Dalamud.Game;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Interface.Colors;
using ECommons;
using ECommons.Automation.NeoTaskManager;
using ECommons.Configuration;
using ECommons.Hooks;
using ECommons.Hooks.ActionEffectTypes;
using ECommons.LanguageHelpers;
using ECommons.Throttlers;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Common.Configuration;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Newtonsoft.Json;
using Reloaded.Hooks.Definitions.Structs;
using Splatoon.Gui.Scripting;
using System.Diagnostics.CodeAnalysis;
using static Dalamud.Interface.Utility.Raii.ImRaii;
using TcUiKit;


namespace Splatoon.SplatoonScripting;

/// <summary>
/// 帶設定型別的腳本基底。繼承它就可以直接用 <c>C</c> 取用自己的設定,
/// 不必每次寫 <c>Controller.GetConfig&lt;MyConfig&gt;()</c>。
/// </summary>
/// <remarks>
/// T 只要求 <c>new()</c>,不要求實作 <c>IEzConfig</c> —— 與上游一致。
/// </remarks>
public abstract class SplatoonScript<T> : SplatoonScript where T : new()
{
    /// <summary>本腳本的設定實例。第一次取用時才從磁碟載入。</summary>
    public T C => Controller.GetConfig<T>();
}

public abstract class SplatoonScript
{
    protected SplatoonScript()
    {
        Controller = new(this);
    }

    /// <summary>
    /// 腳本應該當成「我」的那個玩家。一般遊玩時等於本機玩家;
    /// 只有在副本錄影回放且使用者指定了視角時才會換人。
    /// </summary>
    /// <remarks>
    /// 🔴 可能為 <c>null</c>(未登入/切區中),腳本要判空。
    /// </remarks>
    public IPlayerCharacter BasePlayer => global::Splatoon.Splatoon.BasePlayer;

    private EzThrottler<string>? _ezThrottler;

    /// <summary>
    /// 本腳本專屬的時間節流器(毫秒)。第一次取用時才配置。
    /// </summary>
    /// <remarks>
    /// ⚠️ 每個腳本各有一份,key 不會和別的腳本互撞 —— 這正是它相對於靜態
    /// <c>ECommons.Throttlers.EzThrottler</c> 的意義(那份的 key 是全域且持久的)。
    /// ⚠️ 同一個 key 的**第一次** <c>Throttle()</c> 一律回 <c>true</c>(放行)。
    /// </remarks>
    public EzThrottler<string> EzThrottler => _ezThrottler ??= new();

    private FrameThrottler<string>? _frameThrottler;

    /// <summary>
    /// 本腳本專屬的影格節流器。第一次取用時才配置。
    /// </summary>
    /// <remarks>⚠️ 與 <see cref="EzThrottler"/> 相同:每腳本一份,同 key 首次必放行。</remarks>
    public FrameThrottler<string> FrameThrottler => _frameThrottler ??= new();

    /// <summary>
    /// Controller provides easy access to various helper functions that may be helpful for your script.
    /// </summary>
    public Controller Controller { get; }

    /// <summary>
    /// Metadata of a script that optionally contains author, description, version and script's origin website. This data will be displayed in Splatoon's interface.
    /// </summary>
    public virtual Metadata? Metadata { get; }

    /// <summary>
    /// If you want, you can supply changelog for your script. It will be displayed to user upon script update.
    /// </summary>
    public virtual Dictionary<int, string> Changelog { get; }

    /// <summary>
    /// Indicates whether your script operates strictly within Splatoon, ECommons and Dalamud APIs. 
    /// </summary>
    public virtual bool Safe { get; } = false;

    /// <summary>
    /// 覆寫這個屬性可以改變本腳本的 <c>Controller.TaskManager</c> 預設組態。
    /// 預設值逐字沿用上游:時限 30 秒、開啟除錯輸出。
    /// </summary>
    public virtual TaskManagerConfiguration TaskManagerConfiguration { get; } = new(timeLimitMS: 30000, showDebug: true);

    public InternalData InternalData { get; internal set; } = null!;

    /// <summary>
    /// Valid territories where script will be executed. Specify an empty array if you want it to work in all territories. Use null if you want script to always work without interruption even when client is logged out.
    /// </summary>
    public abstract HashSet<uint>? ValidTerritories { get; }

    /// <summary>
    /// Indicates whether script is currently enabled and should be executed or not.
    /// </summary>
    public bool IsEnabled { get; private set; } = false;

    internal bool IsDisabledByUser => P.Config.DisabledScripts.Contains(InternalData.FullName);

    /// <summary>
    /// Executed once after script is compiled and loaded into memory. Setup your layouts, elements and other static data that is not supposed to change within a game session. You should not setup any hooks or direct Dalamud events here, as method to cleanup is not provided (by design). Such things are to be done in OnEnable method.
    /// </summary>
    public virtual void OnSetup() { }

    /// <summary>
    /// Executed when player enters whitelisted territory. Will not trigger when player moves from one whitelisted territory to another.
    /// </summary>
    public virtual void OnEnable() { }

    /// <summary>
    /// Executed when player leaves whitelisted territory. Will not trigger when player moves from one non-whitelisted territory to another.
    /// </summary>
    public virtual void OnDisable() { }

    /// <summary>
    /// Will be called on combat start. This method will only be called if a script is enabled.
    /// </summary>
    public virtual void OnCombatStart() { }

    /// <summary>
    /// Will be called on combat end. This method will only be called if a script is enabled.
    /// </summary>
    public virtual void OnCombatEnd() { }

    /// <summary>
    /// Will be called on phase change. This method will only be called if a script is enabled. This method will be called if user manually changes phase as well.
    /// </summary>
    /// <param name="newPhase">New phase</param>
    public virtual void OnPhaseChange(int newPhase) { }

    /// <summary>
    /// Will be called on receiving map effect. This method will only be called if a script is enabled.
    /// </summary>
    /// <param name="position">Positional data of map effect. It is not related to actual map coordinates.</param>
    /// <param name="data1">First parameter of map effect.</param>
    /// <param name="data2">Second parameter of map effect.</param>
    public virtual void OnMapEffect(uint position, ushort data1, ushort data2) { }

    /// <summary>
    /// Will be called on receiving object effect. This method will only be called if a script is enabled.
    /// </summary>
    /// <param name="target">Targeted object's ID</param>
    /// <param name="data1">First parameter of object effect.</param>
    /// <param name="data2">Second parameter of object effect.</param>
    public virtual void OnObjectEffect(uint target, ushort data1, ushort data2) { }

    /// <summary>
    /// 上游版本的 object effect 多載,參數型別是 <see cref="uint"/> 而不是 <see cref="ushort"/>。
    /// 值與 <see cref="OnObjectEffect(uint, ushort, ushort)"/> 完全相同,只是零延伸成 32 位元。
    /// </summary>
    /// <remarks>
    /// 📌 遊戲自己就是把這兩個引數當 16 位元讀的,上游的 <see cref="uint"/> 只是加寬宣告,
    /// 高 16 位元遊戲根本不看 ⇒ 零延伸過來不會遺失任何資訊。
    /// </remarks>
    /// <param name="target">Targeted object's ID</param>
    /// <param name="data1">First parameter of object effect.</param>
    /// <param name="data2">Second parameter of object effect.</param>
    public virtual void OnObjectEffect(uint target, uint data1, uint data2) { }

    /// <summary>
    /// Will be called when a tether created between two game objects. This method will only be called if a script is enabled.
    /// </summary>
    /// <param name="source">Source object ID of pair.</param>
    /// <param name="target">Target object ID of pair.</param>
    /// <param name="data2">Second argument of hooked method.</param>
    /// <param name="data3">Third argument of hooked method.</param>
    /// <param name="data5">Fifth argument of hooked method.</param>
    public virtual void OnTetherCreate(uint source, uint target, uint data2, uint data3, uint data5) { }

    /// <summary>
    /// Will be called when a previously created tether between two game objects removed. This method will only be called if a script is enabled.
    /// </summary>
    /// <param name="source">Source object ID of pair.</param>
    /// <param name="data2">Second argument of hooked method.</param>
    /// <param name="data3">Third argument of hooked method.</param>
    /// <param name="data5">Fifth argument of hooked method.</param>
    public virtual void OnTetherRemoval(uint source, uint data2, uint data3, uint data5) { }

    /// <summary>
    /// Will be called when a VFX spawns on a certain game object. This method will only be called if a script is enabled.
    /// </summary>
    /// <param name="target">Object ID that is targeted by VFX.</param>
    /// <param name="vfxPath">VFX game path</param>
    public virtual void OnVFXSpawn(uint target, string vfxPath) { }

    /// <summary>
    /// Will be called when a hostile object starts casting. These are the same messages which layout trigger system receives. This method will only be called if a script is enabled.
    /// </summary>
    /// <param name="source">Object ID that is source by VFX.</param>
    /// <param name="castId">ID of cast action.</param>
    public virtual void OnStartingCast(uint source, uint castId) { }

    /// <summary>
    /// Will be called when a hostile object starts casting. This method will only be called if a script is enabled.
    /// </summary>
    /// <remarks>
    /// 型別名與簽章與上游相同，但資料來源不同：我方是每幀從遊戲已解析好的 CastInfo 組出來的，
    /// 不是封包。差異與限制寫在 <c>Splatoon.Memory.PacketActorCast</c> 的說明裡。
    /// 🔴 <paramref name="packet"/> 指向外掛生命週期內共用的同一塊緩衝，內容每次事件都會被覆寫——
    /// 只能在本方法內就地讀，不要把指標存起來跨呼叫使用。
    /// </remarks>
    /// <param name="sourceId">Source entity id</param>
    /// <param name="packet">Packet</param>
    public virtual unsafe void OnStartingCast(uint sourceId, global::Splatoon.Memory.PacketActorCast* packet) { }

    /// <summary>
    /// Will be called whenever plugin processes a message. These are the same messages which layout trigger system receives. This method will only be called if a script is enabled.
    /// </summary>
    /// <param name="Message"></param>
    public virtual void OnMessage(string Message) { }

    /// <summary>
    /// Will be called when a duty director update is happening, for example, joining, restarting, or wiping in duty. 
    /// </summary>
    /// <param name="category">Director update category</param>
    public virtual void OnDirectorUpdate(DirectorUpdateCategory category) { }

    /// <summary>
    /// 上游版本的 director update 多載,帶完整參數。只是為了讓照上游寫的腳本編得過而存在。
    /// </summary>
    /// <remarks>
    /// 🔴 <b>台服 7.20 沒有 a8／a9,這兩個參數恆為 0。</b>
    /// 台服的 director update 函式只讀到第 7 個引數,第 8、9 個引數的槽位沒有被碰過。
    /// </remarks>
    public virtual void OnDirectorUpdate(nint directorPtr, uint targetId, DirectorUpdateCategory a3, uint a4, uint a5, int a6, int a7, int a8, int a9) { }

    /// <summary>
    /// Will be called after object creation.
    /// </summary>
    /// <param name="newObjectPtr"></param>
    public virtual void OnObjectCreation(nint newObjectPtr) { }

    /// <summary>
    /// Will be called on every ActorControl packet. <b>VOLATILE DATA WARNING.</b>
    /// </summary>
    /// <param name="sourceId"></param>
    /// <param name="command"></param>
    /// <param name="p1"></param>
    /// <param name="p2"></param>
    /// <param name="p3"></param>
    /// <param name="p4"></param>
    /// <param name="p5"></param>
    /// <param name="p6"></param>
    /// <param name="targetId"></param>
    /// <param name="replaying"></param>
    public virtual void OnActorControl(uint sourceId, uint command, uint p1, uint p2, uint p3, uint p4, uint p5, uint p6, ulong targetId, byte replaying) { }

    /// <summary>
    /// 上游(全球服 7.3)版本的 ActorControl 多載,多了 <paramref name="p7"/>／<paramref name="p8"/>。
    /// 只是為了讓照上游寫的腳本編得過而存在。<b>VOLATILE DATA WARNING.</b>
    /// </summary>
    /// <remarks>
    /// 🔴 <b>台服 7.20 沒有 p7／p8,這兩個參數恆為 0。</b>
    /// 台服的呼叫端只傳 10 個引數(到 <paramref name="replaying"/> 為止),
    /// 上游那兩個多出來的參數是全球服後續版本才加的。
    /// ⚠️ 所以這裡**刻意不照抄上游的 12 參數委派去掛 hook** —— 那樣會讓
    /// <paramref name="targetId"/> 與 <paramref name="replaying"/> 整個往後錯兩格讀到未寫入的堆疊,
    /// 而且是靜默的。真實值照 10 參數版傳,p7／p8 補 0。
    /// </remarks>
    public virtual void OnActorControl(uint sourceId, uint command, uint p1, uint p2, uint p3, uint p4, uint p5, uint p6, uint p7, uint p8, ulong targetId, byte replaying) { }

    [Obsolete($"Please use {nameof(OnActionEffectEvent)}")]
    public virtual void OnActionEffect(uint ActionID, ushort animationID, ActionEffectType type, uint sourceID, ulong targetOID, uint damage) { }

    /// <summary>
    /// Called when an ActionEffect Event is received
    /// </summary>
    /// <param name="set"></param>
    public virtual void OnActionEffectEvent(ActionEffectSet set) { }

    /// <summary>
    /// Will be called every framework update. You can execute general logic of your script here. 
    /// </summary>
    public virtual void OnUpdate() { }

    /// <summary>
    /// Called BEFORE director update indicates commence, recommence or wipe; combat start; combat end; disabling.<br></br>
    /// Also called AFTER enabling.<br></br>
    /// You can put cleanup here.
    /// </summary>
    public virtual void OnReset() { }

    /// <summary>
    /// This method is invoked when script is updated. You may notify user about important changes.
    /// </summary>
    /// <param name="previousVersion">Is not necessarily higher than current; if user forces an update - it can be the same.</param>
    public virtual void OnScriptUpdated(uint previousVersion) { }

    /// <summary>
    /// If you override this method, settings section will be added to your script. You can call ImGui methods in this function to draw configuration UI. Keep it simple.
    /// </summary>
    public virtual void OnSettingsDraw() { }

    /// <summary>
    /// Will be called when a buff is gained by a game object. This method will only be called if a script is enabled.
    /// </summary>
    /// <param name="sourceId">Source object ID of buff gain.</param>
    /// <param name="Status">Gained buff Info.</param>
    public virtual void OnGainBuffEffect(uint sourceId, Status Status) { }

    /// <summary>
    /// Will be called when a buff is removed from a game object. This method will only be called if a script is enabled.
    /// </summary>
    /// <param name="sourceId">Source object ID of buff removal.</param>
    /// <param name="Status">Removed buff Infos.</param>
    public virtual void OnRemoveBuffEffect(uint sourceId, Status Status) { }

    /// <summary>
    /// Will be called when a buff is updated on a game object. This method will only be called if a script is enabled.
    /// </summary>
    /// <param name="sourceId">Source object ID of buff update.</param>
    /// <param name="status">Updated status.</param>
    public virtual void OnUpdateBuffEffect(uint sourceId, Status status) { }

    /// <summary>
    /// Returns appropriate string depending on current game language. If not defined for current language, will return first defined string.
    /// </summary>
    /// <param name="en"></param>
    /// <param name="jp"></param>
    /// <param name="de"></param>
    /// <param name="fr"></param>
    /// <param name="cn"></param>
    /// <returns></returns>
    public string Loc(string? en = null, string? jp = null, string? de = null, string? fr = null, string? cn = null)
    {
        return Svc.Data.Language switch
        {
            ClientLanguage.English => en,
            ClientLanguage.Japanese => jp,
            ClientLanguage.German => de,
            ClientLanguage.French => fr,
            // TC(台服)客戶端回報 ClientLanguage 7(TraditionalChinese),舊版 Dalamud 回報 4(ChineseSimplified)。
            // 用數值比較,列舉裡沒有 7 這個名字的 Dalamud 版本也編得過。
            (ClientLanguage)4 or (ClientLanguage)5 or (ClientLanguage)7 => cn,
            _ => null,
        } ?? en ?? jp ?? de ?? fr ?? cn ?? "<null>";
    }

    internal unsafe void DrawConfigurations()
    {
        ImGuiEx.LineCentered("SplatoonScriptConfigurationButtons", () =>
        {
            if(ImGuiEx.IconButtonWithText(FontAwesomeIcon.Plus, "Add new configuration".Loc()))
            {
                var newKey = InternalData.GetFreeConfigurationKey();
                P.Config.ScriptConfigurationNames.GetOrCreate(InternalData.FullName)[newKey] = "New configuration".Loc();
            }
            ImGui.SameLine();
            if(ImGuiEx.IconButtonWithText(FontAwesomeIcon.Paste, "Paste from clipboard".Loc()))
            {
                try
                {
                    var m = JsonConvert.DeserializeObject<ExportedScriptConfiguration>(Paste()!) ?? throw new NullReferenceException();
                    if(!ApplyExportedConfiguration(m, out var error))
                    {
                        Notify.Error(error);
                    }
                }
                catch(Exception e)
                {
                    e.Log();
                    Notify.Error(e.Message);
                }
            }
        });
        var current = InternalData.CurrentConfigurationKey;
        if(ImGui.BeginTable("ConfTable", 2, ImGuiTableFlags.SizingFixedFit | ImGuiTableFlags.Borders))
        {
            ImGui.TableSetupColumn("Name".Loc(), ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableSetupColumn("##control");
            ImGui.TableHeadersRow();

            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGuiEx.TextV(current == "" ? ImGuiColors.ParsedGreen : null, P.Config.DefaultScriptConfigurationNames.SafeSelect(this.InternalData.FullName, "Default Configuration").Loc());
            if(ImGuiEx.HoveredAndClicked("This is the default configuration which can not be removed. Click to load/reload it.".Loc()))
            {
                ApplyDefaultConfiguration();
            }
            ImGui.TableNextColumn();

            if(ImGuiEx.IconButton(FontAwesomeIcon.Copy))
            {
                CopyConfigurationToClipboard("");
            }
            ImGuiEx.Tooltip("Copy this configuration to clipboard".Loc());
            ImGui.SameLine(0, 1);
            if(ImGuiEx.IconButton(FontAwesomeIcon.ProjectDiagram))
            {
                DuplicateConfiguration("");
            }
            ImGuiEx.Tooltip("Duplicate this configuration".Loc());

            ImGui.SameLine(0, 1);
            if(ImGuiEx.IconButton(FontAwesomeIcon.Edit))
            {
                ImGui.OpenPopup($"EditConfDefault");
            }
            ImGuiEx.Tooltip("Rename".Loc());
            if(ImGui.BeginPopup($"EditConfDefault"))
            {
                ImGuiEx.Text($"Please name your configuration".Loc());
                ImGui.SetNextItemWidth(250f.Scale());
                var name = P.Config.DefaultScriptConfigurationNames.SafeSelect(InternalData.FullName, "");
                if(ImGui.InputText("##editval", ref name, 100))
                {
                    if(name == "")
                    {
                        P.Config.DefaultScriptConfigurationNames.Remove(InternalData.FullName);
                    }
                    else
                    {
                        P.Config.DefaultScriptConfigurationNames[InternalData.FullName] = name;
                    }
                }
                ImGui.EndPopup();
            }

            if(TryGetAvailableConfigurations(out var confList))
            {
                foreach(var confKey in confList.Keys.ToArray())
                {
                    var confValue = confList[confKey];
                    ImGui.PushID(confKey);
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    ImGuiEx.TextV(current == confKey ? ImGuiColors.ParsedGreen : null, confValue);
                    if(ImGuiEx.HoveredAndClicked("Click to apply this configuration and reload the script.".Loc()))
                    {
                        ApplyConfiguration(confKey);
                    }
                    ImGui.TableNextColumn();
                    if(ImGuiEx.IconButton(FontAwesomeIcon.Copy))
                    {
                        CopyConfigurationToClipboard(confKey);
                    }
                    ImGuiEx.Tooltip("Copy this configuration to clipboard".Loc());
                    ImGui.SameLine(0, 1);
                    if(ImGuiEx.IconButton(FontAwesomeIcon.ProjectDiagram))
                    {
                        DuplicateConfiguration(confKey);
                    }
                    ImGuiEx.Tooltip("Duplicate this configuration".Loc());
                    ImGui.SameLine(0, 1);
                    if(ImGuiEx.IconButton(FontAwesomeIcon.Edit))
                    {
                        ImGui.OpenPopup($"EditConf");
                    }
                    ImGuiEx.Tooltip("Rename".Loc());
                    if(ImGui.BeginPopup($"EditConf"))
                    {
                        ImGuiEx.Text($"Please name your configuration".Loc());
                        ImGui.SetNextItemWidth(250f.Scale());
                        var name = confValue;
                        if(ImGui.InputText("##editval", ref name, 100))
                        {
                            confList[confKey] = name;
                        }
                        ImGui.EndPopup();
                    }
                    ImGui.SameLine(0, 1);
                    if(ImGuiEx.IconButton(FontAwesomeIcon.Trash, enabled: ImGuiEx.Ctrl))
                    {
                        new TickScheduler(() =>
                        {
                            confList.Remove(confKey);
                            try
                            {
                                DeleteFileToRecycleBin(InternalData.GetConfigPathForConfigurationKey(confKey));
                            }
                            catch(Exception e) { e.Log(); }
                            try
                            {
                                DeleteFileToRecycleBin(InternalData.GetOverridesPathForConfigurationKey(confKey));
                            }
                            catch(Exception e) { e.Log(); }
                            if(InternalData.CurrentConfigurationKey == confKey)
                            {
                                ApplyDefaultConfiguration();
                            }
                        });
                    }
                    ImGui.PopID();
                }
            }

            ImGui.EndTable();
        }
    }

    internal void DuplicateConfiguration(string confKey)
    {
        new TickScheduler(() =>
        {
            try
            {
                if(!TryGetAvailableConfigurations(out var confList))
                {
                    confList = [];
                }
                var m = GetExportedConfiguration(confKey)?.JSONClone() ?? throw new NullReferenceException();
                var name = $"Copy of {confList.SafeSelect(confKey) ?? P.Config.DefaultScriptConfigurationNames.SafeSelect(this.InternalData.FullName, "Default Configuration").Loc()}";
                var name2 = name;
                var i = 0;
                while(confList.ContainsValue(name2))
                {
                    name2 = $"{name} ({++i})";
                }
                if(!ApplyExportedConfiguration(m, out var error, name2))
                {
                    Notify.Error(error);
                }
            }
            catch(Exception e)
            {
                e.Log();
                Notify.Error(e.Message);
            }
        });
    }

    internal void CopyConfigurationToClipboard(string confKey)
    {
        try
        {
            var conf = GetExportedConfiguration(confKey);
            if(conf != null)
            {
                Copy(JsonConvert.SerializeObject(conf));
            }
            else
            {
                DuoLog.Error("Failed to copy configuration".Loc());
            }
        }
        catch(Exception e)
        {
            e.LogDuo();
        }
    }

    internal ExportedScriptConfiguration? GetExportedConfiguration(string? key)
    {
        key ??= InternalData.CurrentConfigurationKey;
        Controller.SaveConfig();
        Controller.SaveOverrides();
        try
        {
            var ec = new ExportedScriptConfiguration()
            {
                TargetScriptName = InternalData.FullName,
                ConfigurationName = Utils.GetScriptConfigurationName(InternalData.FullName, key).NullWhenEmpty() ?? "",
            };
            if(File.Exists(InternalData.GetConfigPathForConfigurationKey(key)))
            {
                ec.Configuration = Utils.BrotliCompress(File.ReadAllBytes(InternalData.GetConfigPathForConfigurationKey(key)));
            }
            if(File.Exists(InternalData.GetOverridesPathForConfigurationKey(key)))
            {
                ec.Overrides = Utils.BrotliCompress(File.ReadAllBytes(InternalData.GetOverridesPathForConfigurationKey(key)));
            }
            return ec;
        }
        catch(Exception e)
        {
            e.Log();
            return null;
        }
    }

    internal bool ApplyExportedConfiguration(ExportedScriptConfiguration configuration, [NotNullWhen(false)] out string? error, string? nameOverride = null)
    {
        if(configuration.TargetScriptName != InternalData.FullName)
        {
            error = "You are attempting to import configuration for another script. \nCurrent script: ??\nYour configuration is for: ??".Loc(InternalData.FullName, configuration.TargetScriptName);
            return false;
        }
        if(configuration.ConfigurationName.IsNullOrEmpty()) configuration.ConfigurationName = "Imported configuration".Loc();
        if(nameOverride != null)
        {
            configuration.ConfigurationName = nameOverride;
        }
        var newKey = InternalData.GetFreeConfigurationKey();
        if(configuration.Configuration != null)
        {
            try
            {
                File.WriteAllBytes(InternalData.GetConfigPathForConfigurationKey(newKey), Utils.BrotliDecompress(configuration.Configuration));
            }
            catch(Exception e)
            {
                error = e.Message;
                e.Log();
                return false;
            }
        }
        if(configuration.Overrides != null)
        {
            try
            {
                File.WriteAllBytes(InternalData.GetOverridesPathForConfigurationKey(newKey), Utils.BrotliDecompress(configuration.Overrides));
            }
            catch(Exception e)
            {
                error = e.Message;
                e.Log();
                return false;
            }
        }
        P.Config.ScriptConfigurationNames.GetOrCreate(InternalData.FullName)[newKey] = configuration.ConfigurationName;
        error = null;
        return true;
    }

    internal bool TryGetAvailableConfigurations([NotNullWhen(true)] out Dictionary<string, string>? confList)
    {
        return P.Config.ScriptConfigurationNames.TryGetValue(InternalData.FullName, out confList);
    }

    internal void ApplyDefaultConfiguration()
    {
        ApplyDefaultConfiguration(out var act);
        act?.Invoke();
    }

    internal void ApplyDefaultConfiguration(out Action? reloadAction)
    {
        P.Config.ActiveScriptConfigurations.Remove(InternalData.FullName);
        if(InternalData.ConfigOpen) TabScripting.RequestOpen = InternalData.FullName;
        if(InternalData.CurrentConfigurationKey != "")
        {
            reloadAction = () => ScriptingProcessor.ReloadScript(this);
        }
        else
        {
            reloadAction = null;
        }
    }

    internal void ApplyConfiguration(string confKey)
    {
        ApplyConfiguration(confKey, out var act);
        act?.Invoke();
    }

    internal void ApplyConfiguration(string confKey, out Action? reloadAction)
    {
        P.Config.ActiveScriptConfigurations[InternalData.FullName] = confKey;
        if(InternalData.ConfigOpen) TabScripting.RequestOpen = InternalData.FullName;
        if(InternalData.CurrentConfigurationKey != confKey)
        {
            reloadAction = () => ScriptingProcessor.ReloadScript(this);
        }
        else
        {
            reloadAction = null;
        }
    }

    internal void DrawRegisteredElements()
    {
        try
        {
            TcUi.InfoMarker($"Non-restricted editing access. Any incorrectly performed changes may cause script to stop working completely. Use reset function if it happens. \n- In general, only edit color, thickness, text, size. \n- If script has it's own color settings, they will be prioritized.\n- Not all script will take whatever you edit here into account.".Loc(), sameLine: false);
            ImGui.SameLine();
            ImGuiEx.TextWrapped(ImGuiColors.DalamudRed, "Non-restricted editing access. Any incorrectly performed changes may cause script to stop working completely. Use reset function if it happens.".Loc());
            if(ImGuiEx.IconButtonWithText(FontAwesomeIcon.Copy, "Export customized settings to clipboard".Loc()))
            {
                GenericHelpers.Copy(JsonConvert.SerializeObject(InternalData.Overrides, new JsonSerializerSettings() { DefaultValueHandling = DefaultValueHandling.Populate }));
                //Notify.Success("Copied to clipboard".Loc());
            }
            ImGui.SameLine();
            if(ImGuiEx.IconButtonWithText(FontAwesomeIcon.Paste, "Import customized settings from clipboard (hold CTRL+click)".Loc()))
            {
                if(ImGui.GetIO().KeyCtrl)
                {
                    try
                    {
                        var x = JsonConvert.DeserializeObject<OverrideData>(GenericHelpers.Paste()!);
                        if(x != null)
                        {
                            foreach(var e in x.Elements.Values) e.PrepareImportedElement();
                            if(ImGui.GetIO().KeyShift || x.Elements.All(z => Controller.GetRegisteredElements().ContainsKey(z.Key)))
                            {
                                InternalData.Overrides = x;
                                Controller.ApplyOverrides();
                                Controller.SaveOverrides();
                                Notify.Success("Import success");
                            }
                            else
                            {
                                Notify.Error("Import contains keys that were not registered by script.\nImport blocked.\nTo override, hold CTRL+SHIFT while importing.");
                            }
                        }
                    }
                    catch(Exception e)
                    {
                        e.Log();
                        Notify.Error(e.Message);
                    }
                }
            }
            ImGui.Checkbox($"Enable unconditional element preview".Loc(), ref InternalData.UnconditionalDraw);
            if(InternalData.UnconditionalDraw)
            {
                if(ImGui.Button("Preview draw all".Loc()))
                {
                    Controller.GetRegisteredElements().Each(x => InternalData.UnconditionalDrawElements.Add(x.Key));
                }
                ImGui.SameLine();
                if(ImGui.Button("Preview draw none".Loc()))
                {
                    InternalData.UnconditionalDrawElements.Clear();
                }
            }
            foreach(var x in Controller.GetRegisteredElements())
            {
                ImGui.PushID(x.Value.GUID);
                if(InternalData.UnconditionalDraw)
                {
                    ImGuiEx.CollectionCheckbox($"Preview draw".Loc(), x.Key, InternalData.UnconditionalDrawElements);
                    ImGui.SameLine();
                }
                if(ImGuiEx.IconButtonWithText(FontAwesomeIcon.Copy, "Copy to clipboard".Loc()))
                {
                    GenericHelpers.Copy(JsonConvert.SerializeObject(x.Value, new JsonSerializerSettings { DefaultValueHandling = DefaultValueHandling.Ignore }));
                }
                ImGui.SameLine();
                if(ImGuiEx.IconButtonWithText(FontAwesomeIcon.Edit, "Edit".Loc()))
                {
                    if(!InternalData.Overrides.Elements.ContainsKey(x.Key))
                    {
                        Notify.Info($"Created override for {x.Key}");
                        InternalData.Overrides.Elements[x.Key] = x.Value.JSONClone();
                    }
                    P.PinnedElementEditWindow.Open(this, x.Key);
                }
                ImGui.SameLine();
                if(InternalData.Overrides.Elements.ContainsKey(x.Key))
                {
                    ImGuiEx.CollectionCheckbox("Reset".Loc(), x.Key, InternalData.ElementsResets);
                }
                ImGui.SameLine();
                ImGuiEx.Text($"[{x.Key}] {x.Value.Name}");
                ImGui.PopID();
            }
            if(InternalData.ElementsResets.Count > 0)
            {
                if(ImGuiEx.IconButtonWithText((FontAwesomeIcon)'\uf0e2', "Reset selected elements and reload script".Loc()))
                {
                    foreach(var x in InternalData.ElementsResets)
                    {
                        InternalData.Overrides.Elements.Remove(x);
                    }
                    Controller.SaveOverrides();
                    ScriptingProcessor.ReloadScript(this);
                }
            }
        }
        catch(Exception e)
        {
            e.Log();
        }
    }

    public bool DoSettingsDraw => GetType().GetMethod(nameof(OnSettingsDraw))?.DeclaringType != typeof(SplatoonScript);

    internal bool Enable()
    {
        if(IsEnabled || IsDisabledByUser || !InternalData.Allowed || InternalData.Blacklisted)
        {
            return false;
        }
        try
        {
            PluginLog.Information($"Enabling script {InternalData.Name}");
            OnEnable();
        }
        catch(Exception ex)
        {
            ScriptingProcessor.LogError(this, ex, nameof(Enable));
        }
        IsEnabled = true;
        ScriptingProcessor.OnReset(this);
        return true;
    }

    internal bool Disable()
    {
        // 存檔擲例外不能擋住停用：UpdateState／ReloadAll 的迴圈會連帶中斷後面的腳本。
        try
        {
            Controller.SaveConfig();
        }
        catch(Exception ex)
        {
            ScriptingProcessor.LogError(this, ex, "SaveConfig");
        }
        if(!IsEnabled)
        {
            return false;
        }
        ScriptingProcessor.OnReset(this);
        try
        {
            // TaskManager 是延遲建立的:腳本沒用過就是 null,這裡什麼也不做。
            // 用過就必須在停用時釋放,否則它會繼續跑排隊中的工作。
            Controller.TaskManagerInternal?.Dispose();
            Controller.TaskManagerInternal = null;
        }
        catch(Exception ex)
        {
            ScriptingProcessor.LogError(this, ex, "TaskManager.Dispose");
        }
        try
        {
            PluginLog.Information($"Disabling script {this}");
            OnDisable();
        }
        catch(Exception ex)
        {
            ScriptingProcessor.LogError(this, ex, nameof(Disable));
        }
        IsEnabled = false;
        return true;
    }

    internal void DrawConfigurationSelector(int width = 0)
    {
        if(TryGetAvailableConfigurations(out var configurations))
        {
            var activeConf = InternalData.CurrentConfigurationKey;
            var activeConfName = configurations.SafeSelect(activeConf) ?? activeConf.NullWhenEmpty() ?? P.Config.DefaultScriptConfigurationNames.SafeSelect(this.InternalData.FullName, "Default Configuration");
            if(width == 0)
            {
                ImGuiEx.SetNextItemFullWidth();
            }
            else
            {
                ImGui.SetNextItemWidth(width);
            }
            if(ImGui.BeginCombo("##confs", $"{activeConfName}", ImGuiComboFlags.HeightLarge))
            {
                if(ImGui.Selectable(P.Config.DefaultScriptConfigurationNames.SafeSelect(this.InternalData.FullName, "Default Configuration"), activeConf.IsNullOrEmpty()))
                {
                    ApplyDefaultConfiguration();
                }
                var i = 0;
                foreach(var c in configurations)
                {
                    if(ImGui.Selectable($"{c.Value}##{i++}", c.Key == activeConf))
                    {
                        ApplyConfiguration(c.Key);
                    }
                }
                ImGui.EndCombo();
            }
        }
    }
}