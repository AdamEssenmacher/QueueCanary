using AppKit;
using ObjCRuntime;

namespace QueueCanary.Mac;

public sealed partial class AppDelegate
{
    public override bool ApplicationShouldHandleReopen(NSApplication sender, bool hasVisibleWindows)
    {
        ShowDashboard();
        return true;
    }

    private NSMenuItem[] liveCommands = [];

    private void InstallMenu()
    {
        var app = NSApplication.SharedApplication;
        var main = new NSMenu();
        NSMenu Menu(string title)
        {
            var child = new NSMenu(title);
            main.AddItem(new NSMenuItem(title) { Submenu = child });
            return child;
        }

        static NSMenuItem ActionItem(string title, string key, string action) =>
            new(title, new Selector(action), key);

        NSMenuItem Route(string title, string key, string destination) =>
            new(title, key, (_, _) =>
            {
                ShowDashboard();
                session.Navigate(destination);
            });

        var application = Menu("QueueCanary");
        application.AddItem(ActionItem("About QueueCanary", "", "orderFrontStandardAboutPanel:"));
        application.AddItem(NSMenuItem.SeparatorItem);
        var settingsItem = Route("Settings…", ",", "@settings");
        application.AddItem(settingsItem);
        application.AddItem(NSMenuItem.SeparatorItem);
        application.AddItem(ActionItem("Hide QueueCanary", "h", "hide:"));
        application.AddItem(ActionItem("Show All", "", "unhideAllApplications:"));
        application.AddItem(NSMenuItem.SeparatorItem);
        application.AddItem(ActionItem("Quit QueueCanary", "q", "terminate:"));

        var file = Menu("File");
        file.AddItem(new NSMenuItem("Show Dashboard", "0", (_, _) => ShowDashboard()));
        file.AddItem(ActionItem("Close Window", "w", "performClose:"));

        var edit = Menu("Edit");
        edit.AddItem(ActionItem("Undo", "z", "undo:"));
        edit.AddItem(NSMenuItem.SeparatorItem);
        edit.AddItem(ActionItem("Cut", "x", "cut:"));
        edit.AddItem(ActionItem("Copy", "c", "copy:"));
        edit.AddItem(ActionItem("Paste", "v", "paste:"));
        edit.AddItem(ActionItem("Select All", "a", "selectAll:"));
        edit.AddItem(NSMenuItem.SeparatorItem);
        edit.AddItem(Route("Find Jobs…", "f", "@find"));

        var view = Menu("View");
        view.AddItem(Route("All Jobs", "1", ""));
        view.AddItem(Route("Queued", "2", "@status/Queued"));
        view.AddItem(Route("Running", "3", "@status/Running"));
        var historyItem = Route("Usage History", "4", "@history");
        view.AddItem(historyItem);
        view.AddItem(NSMenuItem.SeparatorItem);
        var refreshItem = new NSMenuItem("Refresh", "r", (_, _) => session.Refresh(true));
        view.AddItem(refreshItem);
        liveCommands = [settingsItem, historyItem, refreshItem];
        view.AddItem(Route("Session Diagnostics…", "d", "@diagnostics"));

        var window = Menu("Window");
        window.AddItem(ActionItem("Minimize", "m", "performMiniaturize:"));
        window.AddItem(ActionItem("Zoom", "", "performZoom:"));
        window.AddItem(ActionItem("Bring All to Front", "", "arrangeInFront:"));
        app.MainMenu = main;
        app.WindowsMenu = window;
    }
}
