#if DESKTOP_PRODUCTION
using System.Xml.Linq;

namespace Haoduoyu.OriginalUi;

internal static class NotificationContent
{
    internal static XElement Create(string protocol,TrayRow row,Guid open,Guid complete,Guid later)
    {
        string Link(Guid token)=>protocol+":"+token.ToString("N");
        XElement Action(string name,Guid token)=>new("action",new XAttribute("content",name),new XAttribute("arguments",Link(token)),new XAttribute("activationType","protocol"));
        return new XElement("toast",new XAttribute("launch",Link(open)),new XAttribute("activationType","protocol"),
            new XElement("visual",new XElement("binding",new XAttribute("template","ToastGeneric"),
                new XElement("text",row.Kind=="work"?"工作提醒":"今日待办"),new XElement("text",row.Text))),
            new XElement("actions",row.Kind=="work"?Action("查看",open):Action("完成",complete),Action("稍后 15 分钟",later)));
    }
}
#endif
