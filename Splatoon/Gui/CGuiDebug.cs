using ECommons;
using ECommons.Configuration;
using ECommons.GameFunctions;
using ECommons.LanguageHelpers;
using ECommons.MathHelpers;
using FFXIVClientStructs.FFXIV.Client.Graphics.Environment;
using Lumina.Excel.Sheets;
using Splatoon.Memory;
using Splatoon.SplatoonScripting;
using Splatoon.Utility;
using System.Globalization;

namespace Splatoon;

internal unsafe partial class CGui
{
    private bool autoscrollLog = true;
    private float s2wx, s2wy, s2wz, s2wrx, s2wry;
    private bool s2wb = false;
    private string[] Placeholders = new string[] { "<1>", "<2>", "<3>", "<4>", "<5>", "<6>", "<7>", "<8>", "<d1>", "<d2>", "<d3>", "<d4>", "<t1>", "<t2>", "<h1>", "<h2>", "<me>", "<t>", "<mo>", "<t2t>" };

    private uint obj1 = 0;
    private uint obj2 = 0;
#if DEBUG
    private int off1 = 0;
    private uint rep1 = 0;
#endif
    private string txt = "";
    private Vector4 col = Vector4.Zero;

    private void DisplayDebug()
    {
        if(ImGui.CollapsingHeader("Scripts w/prio list"))
        {
            foreach(var s in ScriptingProcessor.Scripts)
            {
                if(s.InternalData.ContainsPriorityLists())
                {
                    ImGuiEx.Text($"{s.InternalData.FullName} : enabled={!s.IsDisabledByUser}");
                }
            }
        }
        if(ImGui.Button("Copy config"))
        {
            try
            {
                Copy(File.ReadAllText(EzConfig.DefaultConfigurationFileName));
            }
            catch(Exception e)
            {
                e.Log();
            }
        }
        ImGui.BeginChild("##splatoonmaindbg");
        // 例外不往外傳：否則 EndChild 與外層分頁列的 EndTabItem／EndTabBar 都會被跳過。
        try
        {
            DisplayDebugChild();
        }
        catch(Exception e)
        {
            if(debugTabErrors.Add($"{e.GetType().FullName}|{e.Message}")) e.Log();
        }
        finally
        {
            ImGui.EndChild();
        }
    }

    private readonly HashSet<string> debugTabErrors = [];

    private void DisplayDebugChild()
    {
        if(ImGui.CollapsingHeader("VFX"))
        {
            ImGui.ColorEdit4("col", ref col);
            if(ImGui.Button("Generate donut"))
            {
                //DuoLog.Information($"{FXDonut.Get(col.ToUint())}");
            }
        }
        if(ImGui.CollapsingHeader("EnvManager"))
        {
            var e = (nint)EnvManager.Instance();
            ImGuiEx.TextCopy($"Inst: {e:X16}");
            // EnvManager 是 isPointer 型的 StaticAddress，尚未建立時是 0；對 0 + 36 解參考是攔不到的 AVE，所以先判。
            ImGuiEx.Text($"36: {(e == nint.Zero ? "?" : (*(byte*)(e + 36)).ToString())}");
        }
        if(ImGui.CollapsingHeader("CFC debug"))
        {
            try
            {
                foreach(var x in Svc.Data.GetExcelSheet<TerritoryType>())
                {
                    var n = x.ContentFinderCondition.ValueNullable?.Name.ToString();
                    if(!n.IsNullOrEmpty())
                    {
                        ImGuiEx.Text($"{n}");
                        ImGui.SameLine();
                        ImGui.SetCursorPosX(400f);
                        ImGuiEx.Text($"{x.ContentFinderCondition.Value.ContentType}");
                        ImGui.Separator();
                    }
                }
            }
            catch(Exception e) { e.Log(); }
        }
        {
            var t = Environment.TickCount64 - p.CombatStarted;
            ImGuiEx.Text("CombatStarted = " + t);
        }
        ImGui.SetNextItemWidth(60f);
        ImGui.DragInt($"Message concurrency", ref p.dequeueConcurrency, float.Epsilon);
        ImGui.Separator();
        if(Svc.Objects.LocalPlayer != null)
        {
            var mypos = Utils.GetPlayerPositionXZY();
            ImGuiEx.Text("My pos XYZ: \n" + mypos.X + "\n" + mypos.Y + "\n" + mypos.Z);
            ImGuiEx.Text("Rotation: " + Svc.Objects.LocalPlayer.Rotation);
            var tar = Svc.Targets.Target;
            if(tar != null)
            {
                ImGuiEx.Text("Target pos XYZ: \n" + tar.GetPositionXZY().X + "\n" + tar.GetPositionXZY().Y + "\n" + tar.GetPositionXZY().Z);
                ImGuiEx.Text("Rotation: " + tar.Rotation.ToString());
                ImGuiEx.Text("Hitbox: " + tar.HitboxRadius.ToString());
            }
        }
        ImGui.Separator();
        ImGuiEx.Text("Query WorldToScreen");
        ImGui.PushItemWidth(50f);
        ImGui.DragFloat("##qs2wx", ref s2wx);
        ImGui.SameLine();
        ImGui.DragFloat("##qs2wy", ref s2wy);
        ImGui.SameLine();
        ImGui.DragFloat("##qs2wz", ref s2wz);
        ImGui.PopItemWidth();
        if(ImGui.Button("To my pos"))
        {
            var mypos = Utils.GetPlayerPositionXZY();
            s2wx = mypos.X;
            s2wy = mypos.Y;
            s2wz = mypos.Z;
        }
        ImGui.SameLine();
        if(ImGui.Button("Query"))
        {
            Safe(delegate
            {
                s2wb = Utils.WorldToScreen(new Vector3(s2wx, s2wz, s2wy), out var pos);
                s2wrx = pos.X;
                s2wry = pos.Y;
            });
        }
        ImGui.TextColored(ImGui.ColorConvertU32ToFloat4(s2wb ? Colors.Green : Colors.Red), "X:" + s2wrx + "\nY:" + s2wry);
        ImGui.Separator();
        if(Svc.Objects.LocalPlayer != null)
        {
            ImGuiEx.Text($"Player+1 distance: {Vector3.Distance(Svc.Objects.LocalPlayer.Position, Svc.Objects.LocalPlayer.Position + new Vector3(1, 0, 0))}");
            ImGuiEx.Text($"Player+1+1 distance: {Vector3.Distance(Svc.Objects.LocalPlayer.Position + new Vector3(1, 0, 0), Svc.Objects.LocalPlayer.Position + new Vector3(2, 0, 0))}");
            Utils.WorldToScreen(Svc.Objects.LocalPlayer.Position, out var v1);
            Utils.WorldToScreen(Svc.Objects.LocalPlayer.Position + new Vector3(1, 0, 0), out var v2);
            Utils.WorldToScreen(Svc.Objects.LocalPlayer.Position + new Vector3(2, 0, 0), out var v3);
            Utils.WorldToScreen(Svc.Objects.LocalPlayer.Position + new Vector3(3, 0, 0), out var v4);
            Utils.WorldToScreen(Svc.Objects.LocalPlayer.Position + new Vector3(4, 0, 0), out var v5);
            ImGuiEx.Text($"Screen distance: {Vector2.Distance(v1, v2)}, {Vector2.Distance(v2, v3)}, {Vector2.Distance(v3, v4)}, {Vector2.Distance(v4, v5)}");
            ImGui.Separator();
        }
        ImGuiEx.Text("Camera angle X:" + S.RenderManager.ImGuiLegacyRenderer.Scene.CamAngleX);
        ImGuiEx.Text("Camera angle Y:" + S.RenderManager.ImGuiLegacyRenderer.Scene.CamAngleY);
        ImGuiEx.Text("Camera zoom:" + S.RenderManager.ImGuiLegacyRenderer.Scene.CamZoom);

        if(ImGui.CollapsingHeader("Object table"))
        {
            ImGuiEx.Text("Object table:");
            ImGuiEx.Text("Name".Loc());
            ImGui.SameLine();
            ImGui.SetCursorPosX(200f);
            ImGuiEx.Text("Object ID".Loc());
            ImGui.SameLine();
            ImGui.SetCursorPosX(300f);
            ImGuiEx.Text($"Data ID");
            ImGui.SameLine();
            ImGui.SetCursorPosX(400f);
            ImGuiEx.Text($"Targetable");
            ImGui.SameLine();
            ImGui.SetCursorPosX(500f);
            ImGuiEx.Text($"Visible");
            ImGui.SameLine();
            ImGui.SetCursorPosX(600f);
            ImGuiEx.Text($"Model ID");
            foreach(var a in Svc.Objects)
            {
                Safe(delegate
                {
                    ImGuiEx.Text(a.Name.ToString());
                    ImGui.SameLine();
                    ImGui.SetCursorPosX(200f);
                    ImGuiEx.Text($"{a.EntityId.Format()}");
                    ImGui.SameLine();
                    ImGui.SetCursorPosX(300f);
                    ImGuiEx.Text($"{a.BaseId.Format()}");
                    ImGui.SameLine();
                    ImGui.SetCursorPosX(400f);
                    ImGuiEx.Text($"{a.Struct()->GetIsTargetable()}");
                    ImGui.SameLine();
                    ImGui.SetCursorPosX(500f);
                    ImGuiEx.Text($"{((a is ICharacter chr) ? chr.IsCharacterVisible() : "Not a char")}");
                    ImGui.SameLine();
                    ImGui.SetCursorPosX(600f);
                    ImGuiEx.Text(a is ICharacter chr2 ? $"{chr2.Struct()->ModelContainer.ModelCharaId.Format()}" : "Not a char");
                });
            }
        }
        if(ImGui.CollapsingHeader("NameNpcID"))
        {
            foreach(var x in NameNpcIDs)
            {
                ImGuiEx.Text($"{x.Key} = {x.Value}");
            }
        }
        if(ImGui.CollapsingHeader("CastInfos"))
        {
            foreach(var x in AttachedInfo.CastInfos)
            {
                ImGuiEx.Text($"{x.Key} = {x.Value.ID}, {x.Value.StartTime}");
            }
        }
        if(ImGui.CollapsingHeader("Placeholders"))
        {
            foreach(var x in Placeholders)
            {
                ImGuiEx.Text($"{x}");
                ImGui.SameLine();
                ImGui.SetCursorPosX(60f);
                var ph = ExtendedPronoun.Resolve(x);
                if(ph != null)
                {
                    var obj = Svc.Objects.CreateObjectReference((nint)ph);
                    ImGuiEx.Text($"{obj}");
                }
                else
                {
                    ImGuiEx.Text("null");
                }
            }
        }
        if(ImGui.CollapsingHeader("Distance"))
        {
            if(Svc.Targets.Target.NotNull(out var t))
            {
                ImGuiEx.Text($"Distance c2c 3d: {Vector3.Distance(Svc.Objects.LocalPlayer.Position, t.Position)}");
                ImGuiEx.Text($"Distance c2c 2d: {Vector2.Distance(Svc.Objects.LocalPlayer.Position.ToVector2(), t.Position.ToVector2())}");
                ImGuiEx.Text($"Distance h2h 3d: {Vector3.Distance(Svc.Objects.LocalPlayer.Position, t.Position) - Svc.Objects.LocalPlayer.HitboxRadius - t.HitboxRadius}");
                ImGuiEx.Text($"Distance h2h 2d: {Vector2.Distance(Svc.Objects.LocalPlayer.Position.ToVector2(), t.Position.ToVector2()) - Svc.Objects.LocalPlayer.HitboxRadius - t.HitboxRadius}");
                ImGuiEx.Text($"Distance c2h 3d: {Vector3.Distance(Svc.Objects.LocalPlayer.Position, t.Position) - Svc.Objects.LocalPlayer.HitboxRadius}");
                ImGuiEx.Text($"Distance c2h 2d: {Vector2.Distance(Svc.Objects.LocalPlayer.Position.ToVector2(), t.Position.ToVector2()) - Svc.Objects.LocalPlayer.HitboxRadius}");
            }
        }
        if(ImGui.CollapsingHeader("Object Effects"))
        {
            foreach(var x in AttachedInfo.ObjectEffectInfos)
            {
                ImGuiEx.Text($"{((long)x.Key).Format()}");
                foreach(var z in x.Value)
                {
                    ImGuiEx.Text($"    {z.data1}, {z.data2}, {z.AgeF:F1}");
                }
            }
        }
        ImGui.SetNextItemWidth(100f);
        ImGuiEx.InputUint("Object 1", ref obj1);
#if DEBUG
        // 出貨版不提供：對物件位址寫任意位移，寫錯即崩且 try/catch 攔不到。
        ImGui.SameLine();
        ImGui.SetNextItemWidth(100f);
        ImGui.InputInt("offset", ref off1);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(100f);
        ImGuiEx.InputUint("value", ref rep1);
        ImGui.SameLine();
        if(ImGui.Button("Do (dangerous)"))
        {
            var o1 = Svc.Objects.FirstOrDefault(x => x.EntityId == obj1);
            if(o1 != null)
            {
                var addr = o1.Address + off1;
                *(byte*)addr = (byte)rep1;
            }
        }
#else
        ImGui.SameLine();
        ImGuiEx.Text(Dalamud.Interface.Colors.ImGuiColors.DalamudGrey, "（記憶體寫入工具只在開發版提供）");
#endif
        ImGui.SetNextItemWidth(100f);
        ImGuiEx.InputUint("Object 2", ref obj2);
        if(ImGui.Button("Copy difference"))
        {
            try
            {
                var o1 = Svc.Objects.First(x => x.EntityId == obj1);
                var o2 = Svc.Objects.First(x => x.EntityId == obj2);
                var result = new List<string>();
                for(var i = 0; i <= 0x1A0; i++)
                {
                    var x1 = *(byte*)(o1.Address + i);
                    var x2 = *(byte*)(o2.Address + i);
                    if(x1 != x2)
                    {
                        result.Add($"+{i:X}: {x1}, {x2}");
                    }
                }
                ImGui.SetClipboardText(result.Join("\n"));
            }
            catch(Exception e)
            {
                e.Log();
            }
        }
    }
}
