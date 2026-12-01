#if DESKTOP_PRODUCTION
using Forms = System.Windows.Forms;

namespace Haoduoyu.OriginalUi;

internal sealed record TrayRow(string Id, string Text, int Version, bool Completed, string Kind, string Date);
internal sealed record TraySnapshot(string Day, int Total, TrayRow[] Rows, TrayRow[] Alerts);
internal static class TrayMenu
{
    internal static Forms.ContextMenuStrip Build(TraySnapshot data, Action<TrayRow> toggle, Action open, Action quit)
    {
        var menu = new Forms.ContextMenuStrip { ShowImageMargin = false, ShowCheckMargin = true };
        menu.Items.Add(new Forms.ToolStripMenuItem("今日待办 · " + data.Day) { Enabled = false });
        foreach (var row in data.Rows.Take(5)) {
            var text = string.Join(' ',row.Text.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries));
            var item = new Forms.ToolStripMenuItem(text.Length > 48 ? text[..48] + "…" : text) {
                Checked = row.Completed, ToolTipText = row.Text, AutoToolTip = false
            };
            item.Click += (_,_) => toggle(row);
            menu.Items.Add(item);
        }
        if (data.Total == 0) menu.Items.Add(new Forms.ToolStripMenuItem("当天没有待办") { Enabled = false });
        if (data.Total > 5) menu.Items.Add("还有 " + (data.Total - 5) + " 项…",null,(_,_) => open());
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("打开工作台",null,(_,_) => open());
        menu.Items.Add("退出",null,(_,_) => quit());
        return menu;
    }
}
#endif
