namespace Splatoon.Modules;

internal static class SplatoonIPC
{
    internal static void Init()
    {
        // 先註冊再廣播：Dalamud 的 SendMessage 不攔訂閱者例外，訂閱者擲例外不可讓 IsLoaded 缺席。
        Svc.PluginInterface.GetIpcProvider<bool>("Splatoon.IsLoaded").RegisterFunc(() => { return true; });
        try
        {
            Svc.PluginInterface.GetIpcProvider<bool>("Splatoon.Loaded").SendMessage();
        }
        catch(Exception e)
        {
            PluginLog.Warning($"[Splatoon] 廣播 Splatoon.Loaded 時有訂閱的插件擲出例外（Splatoon.IsLoaded 已註冊、不受影響）：{e}");
        }
    }

    internal static void Dispose()
    {
        Svc.PluginInterface.GetIpcProvider<bool>("Splatoon.IsLoaded").UnregisterFunc();
        Svc.PluginInterface.GetIpcProvider<bool>("Splatoon.Unloaded").SendMessage();
    }
}
