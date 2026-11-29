using System.Drawing;
using System.Windows;
using Forms = System.Windows.Forms;

namespace RGBender;

internal sealed class TrayIcon : IDisposable
{
    private readonly Icon icon;
    private readonly Forms.ContextMenuStrip menu;
    private readonly Forms.NotifyIcon notify;

    public TrayIcon(MainWindow window)
    {
        var asset = Application.GetResourceStream(new Uri("/RGBender;component/Assets/RGBender.ico", UriKind.Relative)) ??
            throw new InvalidOperationException("The tray icon resource is missing.");
        using var stream = asset.Stream;
        using var source = new Icon(stream);
        icon = (Icon)source.Clone();
        menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Open RGBender", null, (_, _) => window.Dispatcher.InvokeAsync(window.ShowFromTray));
        menu.Items.Add("Exit RGBender", null, (_, _) => window.Dispatcher.InvokeAsync(window.RequestExit));
        notify = new Forms.NotifyIcon { ContextMenuStrip = menu, Icon = icon, Text = "RGBender" };
        notify.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) window.Dispatcher.InvokeAsync(window.ShowFromTray); };
    }

    public bool Visible { set => notify.Visible = value; }

    public void Dispose()
    {
        notify.Dispose();
        menu.Dispose();
        icon.Dispose();
    }
}
