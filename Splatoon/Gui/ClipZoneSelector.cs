using Dalamud.Interface.Windowing;
using ECommons.LanguageHelpers;
using Splatoon.Utility;

namespace Splatoon.Gui;

internal class ClipZoneSelector : Window
{
    public ClipZoneSelector() : base("Splatoon clip zone selector", ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.AlwaysUseWindowPadding | ImGuiWindowFlags.NoSavedSettings, true)
    {
        RespectCloseHotkey = false;
        Position = Vector2.Zero;
    }

    public override void PreDraw()
    {
        // Dalamud Window 基底類別的 PreDraw() 負責推每視窗不透明度(標題列右鍵選單那個滑桿)。
        // 覆寫而不呼叫 base 會讓那個內建功能對本視窗靜默半失效;base 的 push 要在最外層,
        // 才能與 PostDraw 結尾的 base.PostDraw() 構成後進先出的成對 pop。
        base.PreDraw();
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 0f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        ImGui.SetNextWindowSize(ImGuiHelpers.MainViewport.Size);
    }

    private volatile int upd = -1;
    private int selected = -1;
    private int bringToFront = -1;
    private int mainIndex = 0;

    public override void OnOpen()
    {
        upd = -1;
        selected = -1;
    }

    public override void PostDraw()
    {
        var toRem = -1;
        for(var i = 0; i < P.Config.ClipZones.Count; i++)
        {
            var invalidText = string.Empty;
            var r = P.Config.ClipZones[i];
            ImGuiHelpers.ForceNextWindowMainViewport();
            var cond = upd == i ? ImGuiCond.Always : ImGuiCond.Appearing;
            if(upd == i)
            {
                upd = -1;
            }
            ImGuiHelpers.SetNextWindowPosRelativeMainViewport(new(r.Rect.X, r.Rect.Y), cond);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
            ImGui.SetNextWindowSize(new(r.Rect.Width, r.Rect.Height), cond);
            ImGui.SetNextWindowSizeConstraints(new(10, 10), ImGuiHelpers.MainViewport.Size);
            var col = GradientColor.Get(ImGuiEx.Vector4FromRGBA(0x00ff0077), ImGuiEx.Vector4FromRGBA(0x00770077));
            if(r.Rect.X < 0 || r.Rect.Y < 0 || r.Rect.Bottom > ImGuiHelpers.MainViewport.Size.Y || r.Rect.Right > ImGuiHelpers.MainViewport.Size.X)
            {
                invalidText = "     Zone should be within screen boundaries";
                col = GradientColor.Get(ImGuiEx.Vector4FromRGBA(0xff000077), ImGuiEx.Vector4FromRGBA(0x77000077));
            }
            if(selected == i)
            {
                if(invalidText == "")
                {
                    col = GradientColor.Get(ImGuiEx.Vector4FromRGBA(0x00ffff77), ImGuiEx.Vector4FromRGBA(0x00777777));
                }
                else
                {
                    col = GradientColor.Get(ImGuiEx.Vector4FromRGBA(0xff00ff77), ImGuiEx.Vector4FromRGBA(0x77007777));
                }
                selected = -1;
            }
            ImGui.PushStyleColor(ImGuiCol.WindowBg, ImGuiEx.Vector4FromRGBA(Colors.Transparent));
            if(i == bringToFront)
            {
                bringToFront = -1;
                ImGui.SetNextWindowFocus();
            }
            if(ImGui.Begin($"##renderable{r.GUID}", ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.AlwaysUseWindowPadding | ImGuiWindowFlags.NoScrollbar))
            {
                if(ImGui.IsWindowFocused())
                {
                    selected = i;
                }
                if(CImGui.igFindWindowDisplayIndex(CImGui.igGetCurrentWindow()) < mainIndex)
                {
                    CImGui.igBringWindowToDisplayFront(CImGui.igGetCurrentWindow());
                }
                if(ImGui.IsWindowHovered() && ImGui.IsMouseClicked(ImGuiMouseButton.Right))
                {
                    ImGui.OpenPopup($"Renderable{r.GUID}");
                }
                var x = (int)ImGui.GetWindowPos().X;
                var y = (int)ImGui.GetWindowPos().Y;
                var w = (int)ImGui.GetWindowSize().X;
                var h = (int)ImGui.GetWindowSize().Y;
                ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(10, 10));
                if(ImGui.BeginPopup($"Renderable{r.GUID}"))
                {
                    selected = i;

                    ImGui.SetNextItemWidth(150f.Scale());
                    if(ImGui.InputInt("X", ref x, 1, 10)) upd = i;
                    ImGui.SetNextItemWidth(150f.Scale());
                    if(ImGui.InputInt("Y", ref y, 1, 10)) upd = i;
                    ImGui.SetNextItemWidth(150f.Scale());
                    if(ImGui.InputInt("Width", ref w, 1, 10)) upd = i;
                    ImGui.SetNextItemWidth(150f.Scale());
                    if(ImGui.InputInt("Height", ref h, 1, 10)) upd = i;
                    if(w < 10) w = 10;
                    if(h < 10) h = 10;

                    ImGui.Separator();

                    HandlePopupMenu();
                    ImGui.Separator();
                    if(ImGui.Selectable("Delete this zone".Loc()))
                    {
                        toRem = i;
                        //DuoLog.Information($"to remove: {toRem} ({i})");
                    }
                    ImGui.EndPopup();
                }
                ImGui.PopStyleVar();
                ImGui.Dummy(new(15, 15));
                if(invalidText != "")
                {
                    ImGuiEx.TextWrapped(invalidText);
                }
                ImGuiEx.Text($"   Zone {i}\n   Right-click to open menu.");
                if(w < 10) w = 10;
                if(h < 10) h = 10;
                P.Config.ClipZones[i].Rect = new(x, y, w, h);

                var bCol = (col with { W = 1f }).ToUint();
                ImGui.GetWindowDrawList().AddLine(new(x, y), new(x + w, y), bCol, 5f);
                ImGui.GetWindowDrawList().AddLine(new(x, y), new(x, y + h), bCol, 5f);
                ImGui.GetWindowDrawList().AddLine(new(x + w - 1, y + h - 1), new(x + w - 1, y), bCol, 5f);
                ImGui.GetWindowDrawList().AddLine(new(x + w - 1, y + h - 1), new(x, y + h - 1), bCol, 5f);
            }
            ImGui.End();
            ImGui.PopStyleColor();
            ImGui.PopStyleVar();
        }
        if(toRem > -1)
        {
            P.Config.ClipZones.RemoveAt(toRem);
        }
        ImGui.PopStyleVar(2);
        base.PostDraw();
    }

    public override void Draw()
    {
        mainIndex = CImGui.igFindWindowDisplayIndex(CImGui.igGetCurrentWindow());
        ImGui.Dummy(new(20f, 20f));

        ImGuiEx.Text($"       You have {P.Config.ClipZones.Count} clip zones.");
        ImGuiEx.Text($"       Right click to bring context menu.");
        if(ImGui.IsWindowHovered() && ImGui.IsMouseClicked(ImGuiMouseButton.Right))
        {
            ImGui.OpenPopup("Main czs popup");
        }
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(5f, 5f));
        if(ImGui.BeginPopup("Main czs popup"))
        {
            HandlePopupMenu();
            ImGui.EndPopup();
        }
        ImGui.PopStyleVar();
    }

    private void HandlePopupMenu()
    {
        if(P.Config.ClipZones.Count < MAX_CONFIGURABLE_CLIP_ZONES)
        {
            if(ImGui.Selectable("Add new zone".Loc()))
            {
                P.Config.ClipZones.Add(new(100, 100, 300, 300));
            }
            ImGui.Separator();
        }
        for(var i = 0; i < P.Config.ClipZones.Count; i++)
        {
            if(ImGui.Selectable($"Select zone {i}")) bringToFront = i;
        }
        ImGui.Separator();
        if(ImGui.Selectable("Save configuration and exit".Loc()))
        {
            IsOpen = false;
            P.Config.Save();
        }
    }
}
