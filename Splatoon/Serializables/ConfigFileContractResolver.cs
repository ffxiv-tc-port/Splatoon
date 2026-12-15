using Newtonsoft.Json;
using Newtonsoft.Json.Serialization;
using System.Reflection;

namespace Splatoon.Serializables;

/// <summary>
/// 存設定檔（<see cref="Configuration"/>、<see cref="Archive"/>）時，<see cref="Layout"/>／<see cref="Element"/>
/// 的 <c>ShouldSerialize*</c> 一律不看：那些是為了讓匯出字串精簡，套在設定檔上會讓「關掉開關再存檔」
/// 永久丟掉觸發器、距離、凍結等值。匯出（<c>Utils.Serialize</c>）不經這裡，字串照舊。
/// 其他型別（含 <see cref="Configuration"/> 自己）維持預設行為。
/// </summary>
internal sealed class ConfigFileContractResolver : DefaultContractResolver
{
    internal static readonly ConfigFileContractResolver Instance = new();

    protected override JsonProperty CreateProperty(MemberInfo member, MemberSerialization memberSerialization)
    {
        var property = base.CreateProperty(member, memberSerialization);
        // Layout.Elements 是早已遷移掉的舊欄位，ShouldSerializeElements 恆 false 是要它永遠不寫出，不是精簡。
        if((property.DeclaringType == typeof(Layout) && property.UnderlyingName != "Elements") || property.DeclaringType == typeof(Element))
        {
            property.ShouldSerialize = null;
        }
        return property;
    }
}
