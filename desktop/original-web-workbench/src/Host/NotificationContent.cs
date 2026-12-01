#if DESKTOP_PRODUCTION
using System.Text;
using System.Xml.Linq;

namespace Haoduoyu.OriginalUi;

internal static class NotificationContent
{
    internal static XElement Create(string protocol,TrayRow row,Guid open,Guid complete,Guid later)
    {
        string Link(Guid token)=>protocol+":"+token.ToString("N");
        XElement Action(string name,Guid token)=>new("action",new XAttribute("content",name),new XAttribute("arguments",Link(token)),new XAttribute("activationType","protocol"));
        var message=new StringBuilder();
        foreach(var rune in row.Text.EnumerateRunes()){
            if(message.Length+rune.Utf16SequenceLength>224){message.Append('…');break;}
            if(Rune.IsWhiteSpace(rune)){if(message.Length>0&&message[^1]!=' ')message.Append(' ');continue;}
            if(rune.Value>=32 && rune.Value is not (0xfffe or 0xffff))message.Append(rune.ToString());
        }
        return new XElement("toast",new XAttribute("launch",Link(open)),new XAttribute("activationType","protocol"),
            new XElement("visual",new XElement("binding",new XAttribute("template","ToastGeneric"),
                new XElement("text",row.Kind=="work"?"工作提醒":"今日待办"),new XElement("text",message.ToString()))),
            new XElement("actions",row.Kind=="work"?Action("查看",open):Action("完成",complete),Action("稍后 15 分钟",later)));
    }
}
#endif
