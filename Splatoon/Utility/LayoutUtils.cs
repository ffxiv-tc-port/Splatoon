using Dalamud.Game.ClientState.Conditions;
using ECommons.GameFunctions;
using ECommons.GameHelpers;
using ECommons.MathHelpers;
using Splatoon.Memory;
using Splatoon.Structures;
using System.Text.RegularExpressions;
using static FFXIVClientStructs.FFXIV.Client.Game.Character.VfxContainer;

namespace Splatoon.Utility;
public static unsafe class LayoutUtils
{
    public static bool IsAttributeMatches(Element e, IGameObject o)
    {
        if(e.refActorComparisonAnd)
        {
            return (e.refActorNameIntl.Get(e.refActorName) == String.Empty || IsNameMatches(e, o)) &&
             (e.refActorModelID == 0 || (o is ICharacter c && c.Struct()->ModelContainer.ModelCharaId == e.refActorModelID)) &&
             (e.refActorObjectID == 0 || o.EntityId == e.refActorObjectID) &&
             (e.refActorDataID == 0 || o.BaseId == e.refActorDataID) &&
             (e.refActorNPCID == 0 || o.Struct()->GetNameId() == e.refActorNPCID) &&
             (e.refActorPlaceholder.Count == 0 || IsPlaceholderMatches(e, o)) &&
             (e.refActorNPCNameID == 0 || (o is ICharacter c2 && c2.NameId == e.refActorNPCNameID)) &&
             (e.refActorVFXPath == "" || (AttachedInfo.TryGetSpecificVfxInfo(o, e.refActorVFXPath, out var info) && info.Age.InRange(e.refActorVFXMin, e.refActorVFXMax))) &&
             ((e.refActorObjectEffectData1 == 0 && e.refActorObjectEffectData2 == 0) || (AttachedInfo.ObjectEffectInfos.TryGetValue(o.Address, out var einfo) && IsObjectEffectMatches(e, o, einfo)) &&
             (e.refActorNamePlateIconID == 0 || o.Struct()->NamePlateIconId == e.refActorNamePlateIconID));
        }
        else
        {
            if(e.refActorComparisonType == 0 && IsNameMatches(e, o)) return true;
            if(e.refActorComparisonType == 1 && o is ICharacter c && c.Struct()->ModelContainer.ModelCharaId == e.refActorModelID) return true;
            if(e.refActorComparisonType == 2 && o.EntityId == e.refActorObjectID) return true;
            if(e.refActorComparisonType == 3 && o.BaseId == e.refActorDataID) return true;
            if(e.refActorComparisonType == 4 && o.Struct()->GetNameId() == e.refActorNPCID) return true;
            if(e.refActorComparisonType == 5 && IsPlaceholderMatches(e, o)) return true;
            if(e.refActorComparisonType == 6 && o is ICharacter c2 && c2.NameId == e.refActorNPCNameID) return true;
            if(e.refActorComparisonType == 7 && AttachedInfo.TryGetSpecificVfxInfo(o, e.refActorVFXPath, out var info) && info.Age.InRange(e.refActorVFXMin, e.refActorVFXMax)) return true;
            if(e.refActorComparisonType == 8 && AttachedInfo.ObjectEffectInfos.TryGetValue(o.Address, out var einfo) && IsObjectEffectMatches(e, o, einfo)) return true;
            if(e.refActorComparisonType == 9 && o.Struct()->NamePlateIconId == e.refActorNamePlateIconID) return true;
            return false;
        }
    }

    // 不用 lambda：捕捉參數 o 會讓每一次 IsAttributeMatches（每個元素×每個物件）都在入口配置閉包。
    private static bool IsPlaceholderMatches(Element e, IGameObject o)
    {
        var placeholders = e.refActorPlaceholder;
        for(var i = 0; i < placeholders.Count; i++)
        {
            if(ResolvePlaceholder(placeholders[i]) == o.Address) return true;
        }
        return false;
    }

    public static bool IsObjectEffectMatches(Element e, IGameObject o, List<CachedObjectEffectInfo> info)
    {
        if(e.refActorObjectEffectLastOnly)
        {
            if(info.Count > 0)
            {
                var last = info[info.Count - 1];
                return last.data1 == e.refActorObjectEffectData1 && last.data2 == e.refActorObjectEffectData2;
            }
            return false;
        }
        else
        {
            // Plain loop, same order and short-circuit as Any(): the lambda captured e and was allocated on every call.
            for(var i = 0; i < info.Count; i++)
            {
                var last = info[i];
                if(last.data1 == e.refActorObjectEffectData1 && last.data2 == e.refActorObjectEffectData2 && last.Age.InRange(e.refActorObjectEffectMin, e.refActorObjectEffectMax)) return true;
            }
            return false;
        }
    }

    public static bool IsNameMatches(Element e, IGameObject o)
    {
        return !string.IsNullOrEmpty(e.refActorNameIntl.Get(e.refActorName)) && (e.refActorNameIntl.Get(e.refActorName) == "*" || GetObjectName(o).ContainsIgnoreCase(e.refActorNameIntl.Get(e.refActorName)));
    }

    // 名字快取只在 Tick 的繪製段開著（Begin／End 夾住），且只給開啟它的執行緒用：
    // 那段期間遊戲不會更新物件表，同一格（ObjectIndex）的物件與名字都不變。
    // 只存格號與字串，不存物件或指標；每次開啟與關閉都清空。
    private static readonly Dictionary<ushort, string> ObjectNameCache = [];
    private static int ObjectNameCacheThread;

    internal static void BeginObjectNameCache()
    {
        ObjectNameCache.Clear();
        ObjectNameCacheThread = Environment.CurrentManagedThreadId;
    }

    internal static void EndObjectNameCache()
    {
        ObjectNameCacheThread = 0;
        ObjectNameCache.Clear();
    }

    private static string GetObjectName(IGameObject o)
    {
        if(ObjectNameCacheThread != Environment.CurrentManagedThreadId) return o.Name.ToString();
        var index = o.ObjectIndex;
        if(!ObjectNameCache.TryGetValue(index, out var name))
        {
            name = o.Name.ToString();
            ObjectNameCache[index] = name;
        }
        return name;
    }

    public static nint ResolvePlaceholder(string ph)
    {
        if(PlaceholderCache.TryGetValue(ph, out var val))
        {
            return val;
        }
        else
        {
            var result = (nint)ExtendedPronoun.Resolve(ph);
            PlaceholderCache[ph] = result;
            return result;
        }
    }

    public static bool CheckTargetingOption(Element e, IGameObject a)
    {
        if(e.refTargetYou)
        {
            return ((e.refActorTargetingYou == 1 && a.TargetObjectId != Svc.Objects.LocalPlayer.EntityId) || (e.refActorTargetingYou == 2 && a.TargetObjectId == Svc.Objects.LocalPlayer.EntityId));
        }

        return false;
    }

    public static bool CheckCharacterAttributes(Element element, IGameObject gameObject, bool ignoreVisibility = false)
    {
        return
            (ignoreVisibility || !element.onlyVisible || (gameObject is ICharacter chr && chr.IsCharacterVisible()))
            && (!element.refActorRequireCast || (gameObject is IBattleChara chr2 && IsCastingMatches(element, chr2) != element.refActorCastReverse))
            && (!element.refActorRequireBuff || (element.refActorBuffId.Count > 0 && gameObject is IBattleChara chr3 && CheckEffect(element, chr3)))
            && (!element.refActorUseTransformation || (gameObject is IBattleChara chr4 && CheckTransformationID(element, chr4)))
            && (!element.refMark || (gameObject is IBattleChara chr5 && Marking.HaveMark(chr5, (uint)element.refMarkID)))
            && (!element.refActorTether || IsTetherMatches(element, gameObject) == !element.refActorIsTetherInvert);
    }

    public static bool IsTetherMatches(Element e, IGameObject obj)
    {
        if(e.refActorIsTetherSource == null || e.refActorIsTetherSource == true)
        {
            if(e.refActorIsTetherLive)
            {
                if(obj is ICharacter chr)
                {
                    var c = chr.Struct();
                    for(int i = 0; i < c->Vfx.Tethers.Length; i++)
                    {
                        var t = c->Vfx.Tethers[i];
                        if(e.refActorTetherParam2 == null || e.refActorTetherParam2 == t.Id)
                        {
                            if(e.refActorTetherConnectedWithPlayer.Count == 0)
                            {
                                return true;
                            }
                            else
                            {
                                foreach(var p in e.refActorTetherConnectedWithPlayer)
                                {
                                    var tar = ExtendedPronoun.Resolve(p);
                                    if(tar != null)
                                    {
                                        if(t.TargetId.ObjectId == tar->EntityId) return true;
                                    }
                                }
                            }
                        }
                    }
                }
            }
            else
            {
                if(AttachedInfo.TetherInfos.TryGetValue(obj.Address, out var tethers))
                {
                    foreach(var t in tethers)
                    {
                        if(t.AgeF >= e.refActorTetherTimeMin && t.AgeF <= e.refActorTetherTimeMax
                            && (e.refActorTetherParam1 == null || e.refActorTetherParam1 == t.Param1)
                            && (e.refActorTetherParam2 == null || e.refActorTetherParam2 == t.Param2)
                            && (e.refActorTetherParam3 == null || e.refActorTetherParam3 == t.Param3)
                            )
                        {
                            if(e.refActorTetherConnectedWithPlayer.Count == 0)
                            {
                                return true;
                            }
                            else
                            {
                                foreach(var p in e.refActorTetherConnectedWithPlayer)
                                {
                                    var tar = ExtendedPronoun.Resolve(p);
                                    if(tar != null)
                                    {
                                        if(t.Target == tar->EntityId) return true;
                                    }
                                }
                            }
                        }
                    }
                }
            }
        }
        if(e.refActorIsTetherSource == null || e.refActorIsTetherSource == false)
        {
            //reverse lookup goes brrrrr
            if(e.refActorIsTetherLive)
            {
                foreach(var o in Svc.Objects)
                {
                    if(o.Address == obj.Address) continue;
                    if(o is ICharacter chr)
                    {
                        var c = chr.Struct();
                        for(int i = 0; i < c->Vfx.Tethers.Length; i++)
                        {
                            var t = c->Vfx.Tethers[i];
                            if(t.TargetId.ObjectId == obj.EntityId && (e.refActorTetherParam2 == null || e.refActorTetherParam2 == t.Id))
                            {
                                if(e.refActorTetherConnectedWithPlayer.Count == 0)
                                {
                                    return true;
                                }
                                else
                                {
                                    foreach(var p in e.refActorTetherConnectedWithPlayer)
                                    {
                                        var tar = ExtendedPronoun.Resolve(p);
                                        if(tar != null)
                                        {
                                            if(tar->EntityId == chr.EntityId) return true;
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
            }
            else
            {
                foreach(var x in AttachedInfo.TetherInfos)
                {
                    if(x.Key == obj.Address) continue;
                    foreach(var t in x.Value)
                    {
                        if(t.AgeF >= e.refActorTetherTimeMin && t.AgeF <= e.refActorTetherTimeMax
                            && (e.refActorTetherParam1 == null || e.refActorTetherParam1 == t.Param1)
                            && (e.refActorTetherParam2 == null || e.refActorTetherParam2 == t.Param2)
                            && (e.refActorTetherParam3 == null || e.refActorTetherParam3 == t.Param3)
                            && t.Target == obj.EntityId
                            )
                        {
                            if(e.refActorTetherConnectedWithPlayer.Count == 0)
                            {
                                return true;
                            }
                            else
                            {
                                foreach(var p in e.refActorTetherConnectedWithPlayer)
                                {
                                    var tar = ExtendedPronoun.Resolve(p);
                                    if(tar != null)
                                    {
                                        if(x.Key == (nint)tar) return true;
                                    }
                                }
                            }
                        }
                    }
                }
            }
        }
        return false;
    }

    public static bool CheckTransformationID(Element e, ICharacter c)
    {
        return e.refActorTransformationID == c.GetTransformationID();
    }

    public static bool IsCastingMatches(Element e, IBattleChara chr)
    {
        if(chr == null) return false;
        if(e.refActorCastId.Count > 0)
        {
            if(chr.IsCasting(e.refActorCastId))
            {
                if(e.refActorUseCastTime)
                {
                    return chr.IsCastInRange(e.refActorCastTimeMin, e.refActorCastTimeMax);
                }
                else
                {
                    return true;
                }
            }
            else
            {
                if(e.refActorUseOvercast)
                {
                    if(AttachedInfo.TryGetCastTime(chr.Address, e.refActorCastId, out var castTime))
                    {
                        return castTime.InRange(e.refActorCastTimeMin, e.refActorCastTimeMax);
                    }
                    else
                    {
                        return false;
                    }
                }
                else
                {
                    return false;
                }
            }
        }
        else
        {
            if(chr.IsCasting())
            {
                if(e.refActorUseCastTime)
                {
                    return chr.IsCastInRange(e.refActorCastTimeMin, e.refActorCastTimeMax);
                }
                else
                {
                    return true;
                }
            }
            else
            {
                return false;
            }
        }
    }

    public static float CastFraction(Element e, IGameObject go)
    {
        if(go is IBattleChara chr)
        {
            float castTime = -1;
            float totalCastTime = 1;
            if(chr.IsCasting(e.refActorCastId))
            {
                castTime = chr.CurrentCastTime;
                totalCastTime = chr.TotalCastTime;
            }
            else if(!(e.refActorUseOvercast && AttachedInfo.TryGetCastTime(chr.Address, e.refActorCastId, out castTime)))
            {
                return 0;
            }

            if(e.refActorUseCastTime)
            {
                castTime -= e.refActorCastTimeMin;
                totalCastTime = e.refActorCastTimeMax - e.refActorCastTimeMin;
            }
            if(castTime <= 0 || totalCastTime <= 0) return 0;
            if(castTime > totalCastTime) return 1;

            return castTime / totalCastTime;
        }
        return 0;
    }

    public static bool CheckEffect(Element e, IBattleChara c)
    {
        if(e.refActorRequireAllBuffs)
        {
            if(e.refActorUseBuffTime)
            {
                return c.StatusList.Where(x => x.RemainingTime.InRange(e.refActorBuffTimeMin, e.refActorBuffTimeMax) && (!e.refActorUseBuffParam || x.Param == e.refActorBuffParam)).Select(x => x.StatusId).ContainsAll(e.refActorBuffId).Invert(e.refActorRequireBuffsInvert);
            }
            else
            {
                return c.StatusList.Where(x => !e.refActorUseBuffParam || x.Param == e.refActorBuffParam).Select(x => x.StatusId).ContainsAll(e.refActorBuffId).Invert(e.refActorRequireBuffsInvert);
            }
        }
        else
        {
            if(e.refActorUseBuffTime)
            {
                return c.StatusList.Where(x => x.RemainingTime.InRange(e.refActorBuffTimeMin, e.refActorBuffTimeMax) && (!e.refActorUseBuffParam || x.Param == e.refActorBuffParam)).Select(x => x.StatusId).ContainsAny(e.refActorBuffId).Invert(e.refActorRequireBuffsInvert);
            }
            else
            {
                return c.StatusList.Where(x => !e.refActorUseBuffParam || x.Param == e.refActorBuffParam).Select(x => x.StatusId).ContainsAny(e.refActorBuffId).Invert(e.refActorRequireBuffsInvert);
            }
        }
    }

    private static readonly ConcurrentDictionary<string, Regex> TriggerRegexes = new();
    private static readonly ConcurrentDictionary<string, byte> TriggerRegexTimeouts = new();
    private const int MaxTriggerRegexes = 512;

    /// <summary>
    /// 觸發器正則：快取、帶逾時（使用者樣式災難性回溯時不卡主執行緒）；樣式編不過＝該觸發器不成立。
    /// 編不過與逾時各只記一次 log。
    /// </summary>
    internal static bool TriggerRegexIsMatch(string pattern, string input)
    {
        if(!TriggerRegexes.TryGetValue(pattern, out var regex))
        {
            string error = null;
            try
            {
                regex = new Regex(pattern, RegexOptions.None, TimeSpan.FromMilliseconds(100));
            }
            catch(ArgumentException e)
            {
                regex = null;
                error = e.Message;
            }
            if(TriggerRegexes.Count >= MaxTriggerRegexes) TriggerRegexes.Clear();
            TriggerRegexes[pattern] = regex;
            if(error != null) PluginLog.Warning($"[Splatoon] 觸發器正則無法編譯，該觸發器視為不成立：{pattern}（{error}）");
        }
        if(regex == null) return false;
        try
        {
            return regex.IsMatch(input);
        }
        catch(RegexMatchTimeoutException)
        {
            if(TriggerRegexTimeouts.TryAdd(pattern, 0)) PluginLog.Warning($"[Splatoon] 觸發器正則比對逾時，該次視為不成立：{pattern}");
            return false;
        }
    }

    public static bool IsLayoutVisible(Layout layout)
    {
        if(!layout.Enabled) return false;
        if(!layout.Group.IsNullOrEmpty() && P.Config.DisabledGroups.Contains(layout.Group)) return false;
        if(layout.DisableInDuty && Svc.Condition[ConditionFlag.BoundByDuty]) return false;
        if((layout.ZoneLockH.Count > 0 && !layout.ZoneLockH.Contains(Svc.ClientState.TerritoryType)).Invert(layout.IsZoneBlacklist)) return false;
        // 場景過濾：環境管理器還沒建立時場景是「不知道」，照本函式其餘條件的語意
        // （不符合就 return false）一律當成不符合 —— 失敗方向是「不畫」，不是崩潰。
        if(layout.Scenes.Count > 0)
        {
            var activeScene = Scene.Current;
            if(activeScene == null || !layout.Scenes.Contains(activeScene.Value)) return false;
        }
        if(layout.Phase != 0 && layout.Phase != P.Phase) return false;
        if(layout.JobLockH.Count > 0 && !layout.JobLockH.Contains(Player.Job)) return false;
        var inCombat = Svc.Condition[ConditionFlag.InCombat];
        var inDuty = Svc.Condition[ConditionFlag.BoundByDuty];
        if((layout.DCond == 1 || layout.DCond == 3) && !inCombat) return false;
        if((layout.DCond == 2 || layout.DCond == 3) && !inDuty) return false;
        if(layout.DCond == 4 && !(inCombat || inDuty)) return false;
        if((layout.DCond == 6 || layout.DCond == 8) && inCombat) return false;
        if((layout.DCond == 7 || layout.DCond == 8) && inDuty) return false;
        if(layout.DCond == 9 && (!inCombat || !inDuty)) return false;
        if(layout.UseDistanceLimit && layout.DistanceLimitType == 0)
        {
            if(Svc.Targets.Target != null)
            {
                var dist = Vector3.Distance(Svc.Targets.Target.GetPositionXZY(), Utils.GetPlayerPositionXZY()) - (layout.DistanceLimitTargetHitbox ? Svc.Targets.Target.HitboxRadius : 0) - (layout.DistanceLimitMyHitbox ? Svc.Objects.LocalPlayer.HitboxRadius : 0);
                if(!(dist >= layout.MinDistance && dist < layout.MaxDistance)) return false;
            }
            else
            {
                return false;
            }
        }
        if(layout.UseTriggers)
        {
            foreach(var t in layout.Triggers)
            {
                if(t.UserDisabled) continue;
                if(t.FiredState == 2) continue;
                if((t.Type == 2 || t.Type == 3) && !t.Disabled)
                {
                    foreach(var CurrentChatMessage in P.CurrentChatMessages)
                    {
                        var trg = t.MatchIntl.Get(t.Match);
                        if(trg != string.Empty &&
                            (t.IsRegex ? TriggerRegexIsMatch(trg, CurrentChatMessage) : CurrentChatMessage.ContainsIgnoreCase(trg))
                            )
                        {
                            if(t.Duration == 0)
                            {
                                t.FiredState = 0;
                            }
                            else
                            {
                                t.FiredState = 1;
                                t.DisableAt.Add(Environment.TickCount64 + (int)(t.Duration * 1000) + (int)(t.MatchDelay * 1000));
                            }
                            if(t.MatchDelay != 0)
                            {
                                t.EnableAt.Add(Environment.TickCount64 + (int)(t.MatchDelay * 1000));
                            }
                            else
                            {
                                layout.TriggerCondition = t.Type == 2 ? 1 : -1;
                            }
                            if(t.FireOnce)
                            {
                                t.Disabled = true;
                            }
                        }
                    }
                }
                if(t.FiredState == 0 && (t.Type == 0 || t.Type == 1))
                {
                    if(P.CombatStarted != 0 && Environment.TickCount64 - P.CombatStarted > t.TimeBegin * 1000)
                    {
                        if(t.Duration == 0)
                        {
                            t.FiredState = 2;
                        }
                        else
                        {
                            t.FiredState = 1;
                            t.DisableAt.Add(Environment.TickCount64 + (int)(t.Duration * 1000));
                        }
                        layout.TriggerCondition = t.Type == 0 ? 1 : -1;
                    }
                }
                for(var e = 0; e < t.EnableAt.Count; e++)
                {
                    if(Environment.TickCount64 > t.EnableAt[e])
                    {
                        layout.TriggerCondition = t.Type == 2 ? 1 : -1;
                        t.EnableAt.RemoveAt(e);
                        break;
                    }
                }
                for(var e = 0; e < t.DisableAt.Count; e++)
                {
                    if(Environment.TickCount64 > t.DisableAt[e])
                    {
                        t.FiredState = (t.Type == 2 || t.Type == 3) ? 0 : 2;
                        t.DisableAt.RemoveAt(e);
                        layout.TriggerCondition = 0;
                        break;
                    }
                }

            }
            if(layout.TriggerCondition == -1 || (layout.TriggerCondition == 0 && layout.DCond == 5)) return false;
        }
        return true;
    }

    public static bool CheckDistanceCondition(Layout i, float x, float y, float z)
    {
        return CheckDistanceCondition(i, new Vector3(x, y, z));
    }

    public static bool CheckDistanceCondition(Layout i, Vector3 v)
    {
        if(i.DistanceLimitType != 1) return true;
        var dist = Vector3.Distance(v, Utils.GetPlayerPositionXZY());
        if(!(dist >= i.MinDistance && dist < i.MaxDistance)) return false;
        return true;
    }

    public static bool CheckDistanceToLineCondition(Layout i, Element e)
    {
        if(i.DistanceLimitType != 1) return true;
        var dist = Vector3.Distance(Utils.FindClosestPointOnLine(Utils.GetPlayerPositionXZY(), new Vector3(e.refX, e.refY, e.refZ), new Vector3(e.offX, e.offY, e.offZ)), Utils.GetPlayerPositionXZY());
        if(!(dist >= i.MinDistance && dist < i.MaxDistance)) return false;
        return true;
    }

    public static bool ShouldDraw(float x1, float x2, float y1, float y2)
    {
        return ((x1 - x2) * (x1 - x2) + (y1 - y2) * (y1 - y2)) < P.Config.maxdistance * P.Config.maxdistance;
    }
}
