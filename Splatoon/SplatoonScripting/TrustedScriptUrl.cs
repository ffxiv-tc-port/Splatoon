using System;

namespace Splatoon.SplatoonScripting;

/// <summary>
/// 腳本來源信任判準。一律比 <see cref="Uri"/> 正規化後的 scheme／host／路徑段，不比原始字串：
/// <c>HttpClient</c> 會把 <c>..</c>／<c>%2e%2e</c> 摺掉，原始字串前綴比對可被繞到別的 repo。
/// 本 org 網址的 ref 只收 <c>HEAD</c>：上游 repo 名＋fork 的 commit SHA 可能取到別人的檔。
/// 本檔只依賴 BCL，離線探針直接連結這份原始碼驗。
/// </summary>
internal static class TrustedScriptUrl
{
    internal const string Org = "ffxiv-tc-port";
    private const string RawHost = "raw.githubusercontent.com";
    private static readonly string[] GitHubHosts = ["github.com", "www.github.com"];

    internal static bool TryParse(string s, out Uri uri)
    {
        uri = null!;
        if(string.IsNullOrWhiteSpace(s)) return false;
        if(!Uri.TryCreate(s, UriKind.Absolute, out var u)) return false;
        if(u.Scheme != Uri.UriSchemeHttps && u.Scheme != Uri.UriSchemeHttp) return false;
        if(u.UserInfo.Length != 0) return false;
        uri = u;
        return true;
    }

    /// <summary>本 org 的 <c>raw.githubusercontent.com/&lt;org&gt;/&lt;repo&gt;/HEAD/…</c> 或 <c>github.com/&lt;org&gt;/&lt;repo&gt;/raw/HEAD/…</c>。</summary>
    internal static bool IsOrgUrl(string url)
    {
        if(!TryParse(url, out var u)) return false;
        if(u.Scheme != Uri.UriSchemeHttps || !u.IsDefaultPort) return false;
        var seg = u.AbsolutePath.Split('/');
        // seg[0] 恆為空字串（AbsolutePath 以 '/' 開頭）。
        int refIndex;
        if(u.Host.Equals(RawHost, StringComparison.OrdinalIgnoreCase))
        {
            refIndex = 3;
        }
        else if(Array.Exists(GitHubHosts, h => u.Host.Equals(h, StringComparison.OrdinalIgnoreCase)))
        {
            if(seg.Length < 5 || seg[3] != "raw") return false;
            refIndex = 4;
        }
        else
        {
            return false;
        }
        if(seg.Length < refIndex + 2) return false;
        if(!seg[1].Equals(Org, StringComparison.OrdinalIgnoreCase)) return false;
        if(seg[2].Length == 0 || seg[2].Contains('%')) return false;
        if(seg[refIndex] != "HEAD") return false;
        for(var i = refIndex + 1; i < seg.Length; i++)
        {
            if(!IsPlainSegment(seg[i])) return false;
        }
        return seg[^1].Length != 0;
    }

    /// <summary>使用者自訂前綴：前綴與網址都正規化後，比 scheme／host／port 相同且路徑以前綴路徑開頭。前綴解析不了就不算。</summary>
    internal static bool MatchesPrefix(string url, string prefix)
    {
        if(!TryParse(url, out var u) || !TryParse(prefix, out var p)) return false;
        if(u.Scheme != p.Scheme || u.Port != p.Port) return false;
        if(!u.Host.Equals(p.Host, StringComparison.OrdinalIgnoreCase)) return false;
        if(!Array.TrueForAll(u.AbsolutePath.Split('/'), IsPlainSegment)) return false;
        return u.AbsolutePath.StartsWith(p.AbsolutePath, StringComparison.Ordinal);
    }

    /// <summary>解碼後仍是點段或含路徑分隔符的段不收：伺服器端若再解一次碼就能跳出前綴。</summary>
    private static bool IsPlainSegment(string segment)
    {
        if(!segment.Contains('%')) return segment != "." && segment != "..";
        string decoded;
        try
        {
            decoded = Uri.UnescapeDataString(segment);
        }
        catch(Exception)
        {
            return false;
        }
        return decoded != "." && decoded != ".." && decoded.IndexOfAny(['/', '\\']) < 0;
    }
}
