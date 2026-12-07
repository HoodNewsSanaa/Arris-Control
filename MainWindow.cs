using System.IO;
using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace ArrisControl;

internal static class Theme
{
    public static Brush Ink=new SolidColorBrush(Color.FromRgb(22,42,63));
    public static Brush Muted=new SolidColorBrush(Color.FromRgb(93,111,131));
    public static Brush Blue=new SolidColorBrush(Color.FromRgb(34,99,179));
    public static void Apply(Application app)
    {
        var button=new Style(typeof(Button));button.Setters.Add(new Setter(Control.PaddingProperty,new Thickness(14,8,14,8)));button.Setters.Add(new Setter(Control.MarginProperty,new Thickness(0,0,8,0)));button.Setters.Add(new Setter(Control.BackgroundProperty,Brushes.White));button.Setters.Add(new Setter(Control.BorderBrushProperty,new SolidColorBrush(Color.FromRgb(207,217,230))));app.Resources.Add(typeof(Button),button);
        var textbox=new Style(typeof(TextBox));textbox.Setters.Add(new Setter(Control.PaddingProperty,new Thickness(9,7,9,7)));textbox.Setters.Add(new Setter(Control.BorderBrushProperty,new SolidColorBrush(Color.FromRgb(203,215,229))));app.Resources.Add(typeof(TextBox),textbox);
        var combo=new Style(typeof(ComboBox));combo.Setters.Add(new Setter(Control.PaddingProperty,new Thickness(8,6,8,6)));app.Resources.Add(typeof(ComboBox),combo);
    }
    public static TextBlock Text(string text,double size=14,Brush? color=null)=>new(){Text=text,FontSize=size,Foreground=color??Ink,TextWrapping=TextWrapping.Wrap};
    public static Border Card(UIElement child)=>new(){Child=child,Background=Brushes.White,CornerRadius=new CornerRadius(8),BorderBrush=new SolidColorBrush(Color.FromRgb(222,229,239)),BorderThickness=new Thickness(1),Padding=new Thickness(20),Margin=new Thickness(0,0,0,14)};
    public static Button Button(string text,RoutedEventHandler click,bool primary=false){var b=new Button{Content=text};if(primary){b.Background=Blue;b.Foreground=Brushes.White;b.BorderBrush=Blue;}b.Click+=click;return b;}
}

internal sealed class MainWindow : Window
{
    readonly ComboBox routerPicker=new(){MinWidth=325};readonly ListBox nav=new(){BorderThickness=new Thickness(0),Background=Brushes.Transparent,Foreground=Brushes.White,DisplayMemberPath="Name",FontSize=15};
    readonly TextBlock title=Theme.Text("Overview",29),description=Theme.Text("",14,Theme.Muted),status=Theme.Text("Select a router to connect locally.",14);
    readonly StackPanel content=new();readonly TextBox filter=new();readonly DataGrid fullGrid=GridFor(("Field","Field","2*"),("Value","Value","*"),("Source","Source","190"));
    readonly DataGrid readGrid=GridFor(("Query","Key","*"),("Result","Status","180"),("Read at","Time","180"));
    readonly TabControl tabs=new();readonly Button refresh,import,export,updates;readonly ProgressBar progress=new(){Height=3,IsIndeterminate=true,Visibility=Visibility.Collapsed};
    readonly Dictionary<string,Snapshot> snapshots=new();readonly bool testMode;readonly CancellationTokenSource cancellation=new();
    RouterClient? client;CredentialRecord? activeRecord;Button? bypassOff,bypassOn;Page page=Catalog.Pages[0];Snapshot? current;bool busy,dirty,rendering,changingSelection;DispatcherTimer? meshPoll;

    public MainWindow(bool testMode=false)
    {
        this.testMode=testMode;Title="Arris Control · Local router manager";Width=1280;Height=860;MinWidth=1100;MinHeight=680;WindowStartupLocation=WindowStartupLocation.CenterScreen;FontFamily=new FontFamily("Segoe UI");FontSize=14;Background=new SolidColorBrush(Color.FromRgb(243,246,250));
        var root=new Grid{Background=Background};root.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(225)});root.ColumnDefinitions.Add(new ColumnDefinition());Content=root;
        var side=new DockPanel{Margin=new Thickness(18,27,14,20)};var sideBorder=new Border{Background=new SolidColorBrush(Color.FromRgb(21,41,62)),Child=side};root.Children.Add(sideBorder);
        var brand=new StackPanel{Margin=new Thickness(0,0,0,26)};brand.Children.Add(Theme.Text("ARRIS CONTROL",21,Brushes.White));brand.Children.Add(Theme.Text("SURFboard mAX · Windows",12,Brushes.LightSteelBlue));DockPanel.SetDock(brand,Dock.Top);side.Children.Add(brand);
        var bottom=new StackPanel{Margin=new Thickness(0,22,0,0)};bottom.Children.Add(Theme.Text("LOCAL MANAGEMENT",11,Brushes.Aquamarine));bottom.Children.Add(Theme.Text("v"+ReleaseUpdater.CurrentVersion,12,Brushes.LightSteelBlue));DockPanel.SetDock(bottom,Dock.Bottom);side.Children.Add(bottom);
        nav.ItemsSource=Catalog.Pages;var itemStyle=new Style(typeof(ListBoxItem));itemStyle.Setters.Add(new Setter(Control.PaddingProperty,new Thickness(10,12,10,12)));itemStyle.Setters.Add(new Setter(FrameworkElement.MarginProperty,new Thickness(0,2,0,2)));nav.ItemContainerStyle=itemStyle;side.Children.Add(nav);
        var main=new Grid{Margin=new Thickness(25,22,25,16)};Grid.SetColumn(main,1);root.Children.Add(main);
        foreach(var h in new[]{GridLength.Auto,GridLength.Auto,GridLength.Auto,new GridLength(1,GridUnitType.Star),GridLength.Auto,GridLength.Auto})main.RowDefinitions.Add(new RowDefinition{Height=h});
        var toolbar=new DockPanel{Margin=new Thickness(0,0,0,22)};main.Children.Add(toolbar);
        var buttons=new StackPanel{Orientation=Orientation.Horizontal};DockPanel.SetDock(buttons,Dock.Right);toolbar.Children.Add(buttons);
        updates=Theme.Button("Updates",async(_,_)=>await CheckUpdatesAsync());export=Theme.Button("Export coverage",(_,_)=>ExportCoverage());refresh=Theme.Button("Refresh",async(_,_)=>await RefreshAsync(),true);buttons.Children.Add(updates);buttons.Children.Add(export);buttons.Children.Add(refresh);
        var connection=new StackPanel{Orientation=Orientation.Horizontal};connection.Children.Add(routerPicker);import=Theme.Button("Credentials ▾",(sender,_)=>{if(sender is Button button && button.ContextMenu is { } menu){menu.PlacementTarget=button;menu.IsOpen=true;}});import.ContextMenu=CredentialMenu();import.Margin=new Thickness(10,0,0,0);connection.Children.Add(import);toolbar.Children.Add(connection);
        var heading=new StackPanel{Margin=new Thickness(0,0,0,14)};heading.Children.Add(title);description.Margin=new Thickness(0,7,0,0);heading.Children.Add(description);Grid.SetRow(heading,1);main.Children.Add(heading);
        var message=new StackPanel();message.Children.Add(status);progress.Margin=new Thickness(0,8,0,0);message.Children.Add(progress);var messageBorder=new Border{Background=new SolidColorBrush(Color.FromRgb(228,239,252)),Padding=new Thickness(13,10,13,10),CornerRadius=new CornerRadius(5),Child=message,Margin=new Thickness(0,0,0,14)};Grid.SetRow(messageBorder,2);main.Children.Add(messageBorder);
        tabs.Items.Add(new TabItem{Header="Settings",Content=new ScrollViewer{Content=content,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Padding=new Thickness(2,16,15,0)}});
        var advanced=new DockPanel();var search=new DockPanel{Margin=new Thickness(0,12,0,10)};search.Children.Add(Theme.Text("Filter fields  "));search.Children.Add(filter);DockPanel.SetDock(search,Dock.Top);advanced.Children.Add(search);advanced.Children.Add(fullGrid);tabs.Items.Add(new TabItem{Header="Full settings",Content=advanced});Grid.SetRow(tabs,3);main.Children.Add(tabs);
        var details=new Expander{Header="Read results",Content=readGrid,Margin=new Thickness(0,12,0,0)};readGrid.MaxHeight=130;Grid.SetRow(details,4);main.Children.Add(details);
        var foot=Theme.Text("Local access · Credentials protected by Windows · Changes are sent only after Save and confirmation",12,Theme.Muted);foot.Margin=new Thickness(0,12,0,0);Grid.SetRow(foot,5);main.Children.Add(foot);
        filter.TextChanged+=(_,_)=>FilterRows();nav.SelectionChanged+=async(_,_)=>await SelectPageAsync();routerPicker.SelectionChanged+=async(_,_)=>await SelectRouterAsync();
        Loaded+=async(_,_)=>{if(!testMode){routerPicker.ItemsSource=CredentialStore.Find();if(routerPicker.Items.Count>0)routerPicker.SelectedIndex=0;else ShowNoCredential();}await Task.CompletedTask;};
        Closing+=OnClosing;Closed+=(_,_)=>{cancellation.Cancel();meshPoll?.Stop();client?.Dispose();cancellation.Dispose();};
        changingSelection=true;nav.SelectedIndex=0;changingSelection=false;description.Text=page.Description;
    }
    static DataGrid GridFor(params (string Header,string Property,string Width)[] columns)
    {
        var grid=new DataGrid{AutoGenerateColumns=false,IsReadOnly=true,CanUserAddRows=false,CanUserDeleteRows=false,HeadersVisibility=DataGridHeadersVisibility.Column,GridLinesVisibility=DataGridGridLinesVisibility.Horizontal,BorderThickness=new Thickness(1),RowHeight=31,EnableRowVirtualization=true,ClipboardCopyMode=DataGridClipboardCopyMode.IncludeHeader};
        foreach(var col in columns){var w=col.Width.EndsWith('*')?new DataGridLength(col.Width=="*"?1:double.Parse(col.Width[..^1]),DataGridLengthUnitType.Star):new DataGridLength(double.Parse(col.Width));grid.Columns.Add(new DataGridTextColumn{Header=col.Header,Binding=new Binding(col.Property),Width=w,MinWidth=75});}return grid;
    }
    bool DiscardEdits()=>!dirty || MessageBox.Show(this,"Discard the unsaved edits on this page?","Unsaved settings",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes;
    void OnClosing(object? sender,CancelEventArgs e){if(!DiscardEdits())e.Cancel=true;}
    async Task SelectPageAsync()
    {
        if(changingSelection || nav.SelectedItem is not Page selected)return;
        if(!DiscardEdits()){changingSelection=true;nav.SelectedItem=page;changingSelection=false;return;}
        page=selected;dirty=false;title.Text=page.Name;description.Text=page.Description;await RefreshAsync();
    }
    async Task SelectRouterAsync()
    {
        if(testMode || busy || changingSelection || routerPicker.SelectedItem is not CredentialRecord r)return;
        if(!DiscardEdits()){changingSelection=true;routerPicker.SelectedItem=activeRecord;changingSelection=false;return;}
        dirty=false;activeRecord=r;client?.Dispose();client=new RouterClient(r){Progress=message=>status.Text=message};snapshots.Clear();await RefreshAsync();
    }
    void SetBusy(bool value)
    {
        busy=value;nav.IsEnabled=!value;routerPicker.IsEnabled=!value;refresh.IsEnabled=!value;import.IsEnabled=!value;export.IsEnabled=!value && snapshots.Count>0;updates.IsEnabled=!value;content.IsEnabled=!value;progress.Visibility=value?Visibility.Visible:Visibility.Collapsed;
    }
    void ShowNoCredential()
    {
        content.Children.Clear();var box=new StackPanel();box.Children.Add(Theme.Text("Connect to your router",22));box.Children.Add(Theme.Text("Acquire the existing router credential through your ARRIS account once, or import a Windows-protected JSON credential. Saved credentials are retained in your credentials folder for subsequent local-only access.",14,Theme.Muted));var actions=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(0,15,0,0)};actions.Children.Add(Theme.Button("Acquire credential",(_,_)=>AcquireCredential(),true));actions.Children.Add(Theme.Button("Import existing JSON",(_,_)=>ImportCredential()));box.Children.Add(actions);content.Children.Add(Theme.Card(box));status.Text="No protected router credential found. Open Credentials to acquire, import, or load one.";
    }
    async Task RefreshAsync(bool discard=true)
    {
        if(busy)return;if(discard && !DiscardEdits())return;
        StopMeshPolling();
        if(client is null){ShowNoCredential();return;}
        SetBusy(true);current=null;content.Children.Clear();fullGrid.ItemsSource=null;readGrid.ItemsSource=null;status.Text="Reading "+page.Name.ToLowerInvariant()+" directly from the router…";
        try
        {
            var result=await client.ReadPageAsync(page,cancellation.Token);current=result;snapshots[page.Id]=result;dirty=false;Render(result);
            activeRecord=client.Record;changingSelection=true;
            try{var profiles=CredentialStore.Find().Where(r=>r.Serial!=activeRecord.Serial || r.Mac!=activeRecord.Mac).ToList();profiles.Insert(0,activeRecord);routerPicker.ItemsSource=profiles;routerPicker.SelectedItem=activeRecord;}
            finally{changingSelection=false;}
            var ok=result.Reads.Count(r=>r.Readable);status.Text=$"Local read complete · {activeRecord.Address} · {ok}/{result.Reads.Count} queries · {result.Time:HH:mm:ss} · Cloud requests: 0";
            if(result.Reads.Any(r=>r.Status=="SessionTimeout"))status.Text+=" · Session expired; refresh to reconnect.";
        }
        catch(Exception ex){status.Text=FriendlyError(ex);}
        finally{SetBusy(false);}
    }
    static string FriendlyError(Exception ex)=>ex is RouterException?ex.Message:ex is OperationCanceledException?"The local request timed out or was cancelled. No save was retried.":"Could not read the router. Check the LAN connection and Windows credential. No cloud fallback was used.";
    void ImportCredential()
    {
        if(!DiscardEdits())return;
        var dialog=new OpenFileDialog{Title="Select the Windows-protected local router credential",Filter="Encrypted credential (*.json)|*.json",Multiselect=false};
        if(dialog.ShowDialog(this)!=true)return;
        try{var record=CredentialStore.Import(dialog.FileName);var list=CredentialStore.Find();routerPicker.ItemsSource=list;routerPicker.SelectedItem=list.First(r=>r.Serial==record.Serial && r.Mac==record.Mac);dirty=false;}
        catch(Exception ex){MessageBox.Show(this,ex is RouterException?ex.Message:"Could not import the protected credential.","Import credential",MessageBoxButton.OK,MessageBoxImage.Error);}
    }
    ContextMenu CredentialMenu()
    {
        var menu=new ContextMenu();
        void Add(string label,RoutedEventHandler click){var item=new MenuItem{Header=label};item.Click+=click;menu.Items.Add(item);}
        Add("Acquire from ARRIS account…",(_,_)=>AcquireCredential());Add("Import protected credential JSON…",(_,_)=>ImportCredential());
        Add("Use a saved credential / history…",(_,_)=>CredentialHistory());menu.Items.Add(new Separator());
        Add("Open credentials folder",(_,_)=>
        {
            try{Directory.CreateDirectory(CredentialStore.UserDirectory);Process.Start(new ProcessStartInfo(CredentialStore.UserDirectory){UseShellExecute=true});}
            catch{MessageBox.Show(this,"Could not open the credentials folder.","Credentials");}
        });return menu;
    }
    void SelectCredential(CredentialRecord record)
    {
        dirty=false;var list=CredentialStore.Find().Where(r=>r.Serial!=record.Serial || r.Mac!=record.Mac).ToList();list.Insert(0,record);routerPicker.ItemsSource=list;routerPicker.SelectedItem=record;
    }
    void AcquireCredential()
    {
        if(busy || !DiscardEdits())return;var dialog=new AcquireWindow{Owner=this};if(dialog.ShowDialog()==true && dialog.SavedRecord is { } record)SelectCredential(record);
    }
    void CredentialHistory()
    {
        if(busy || !DiscardEdits())return;
        var window=new Window{Title="Saved router credential history",Owner=this,Width=780,Height=440,WindowStartupLocation=WindowStartupLocation.CenterOwner,FontSize=14};
        var panel=new DockPanel{Margin=new Thickness(20)};window.Content=panel;
        var note=Theme.Text("Every imported, loaded, or acquired router credential is kept encrypted. Select a verified-format record to use; older versions are retained.",14,Theme.Muted);DockPanel.SetDock(note,Dock.Top);panel.Children.Add(note);
        var list=new ListBox{Margin=new Thickness(0,15,0,15),DisplayMemberPath="Label"};
        var records=CredentialStore.Find(true).Select(r=>new{Record=r,Label=$"{r.Created.ToLocalTime():g} · {r.Serial} · {r.Address}"}).ToArray();list.ItemsSource=records;
        var use=Theme.Button("Use selected credential",(_,_)=>{if(list.SelectedIndex<0)return;SelectCredential(records[list.SelectedIndex].Record);window.Close();},true);DockPanel.SetDock(use,Dock.Bottom);panel.Children.Add(use);panel.Children.Add(list);window.ShowDialog();
    }
    void FilterRows()
    {
        var query=filter.Text.Trim();fullGrid.ItemsSource=current?.Rows.Where(r=>query.Length==0 || r.Field.Contains(query,StringComparison.OrdinalIgnoreCase)||r.Value.Contains(query,StringComparison.OrdinalIgnoreCase)||r.Source.Contains(query,StringComparison.OrdinalIgnoreCase)).ToArray()??[];
    }
    static string Humanize(string field)
    {
        var leaf=field.Split('.').Last();var text=Regex.Replace(leaf,"([a-z])([A-Z])","$1 $2").Replace('_',' ').ToLowerInvariant();
        return text.Length>0?char.ToUpperInvariant(text[0])+text[1..]:field;
    }
    void Render(Snapshot snapshot)
    {
        rendering=true;content.Children.Clear();FilterRows();readGrid.ItemsSource=snapshot.Reads;
        if(page.Id=="diagnostics")RenderDiagnostics(snapshot);
        else if(page.Id=="overview")RenderOverview(snapshot);
        else if(page.Id=="mesh")RenderTopology(snapshot);
        else
        {
            if(page.Id=="internet")content.Children.Add(BuildBypassSection(snapshot));
            foreach(var section in Settings.Sections(snapshot))content.Children.Add(BuildSection(section));
            foreach(var def in Settings.Definitions.Where(d=>d.Collection && snapshot.Data.ContainsKey(d.Key)))
            {
                var add=Theme.Button("Add "+def.Title.ToLowerInvariant(),(_,_)=>
                {
                    var initial=new JsonObject();foreach(var field in def.Fields)initial[field.Key]=field.Kind=="toggle"?"1":field.Kind=="choice"?field.Choices![0].Value:"";
                    content.Children.Insert(0,BuildSection(new(def,def.Container,-1,"",initial,"New "+def.Title.ToLowerInvariant()),true));dirty=true;
                });content.Children.Add(add);
            }
            var editableKeys=Settings.Sections(snapshot).Select(s=>s.Definition.Key).ToHashSet();
            var readOnly=snapshot.Rows.Where(r=>!editableKeys.Contains(r.Source)&&r.Value!="[hidden]").ToArray();
            if(readOnly.Length>0)
            {
                var info=new StackPanel();info.Children.Add(Theme.Text(page.Id=="capabilities"?"Firmware-reported capabilities":"More information",20));
                var table=GridFor(("Information","Label","*"),("Value","Value","*"));table.Margin=new Thickness(0,13,0,0);table.MaxHeight=500;table.ItemsSource=readOnly.Select(r=>new{Label=Humanize(r.Field),r.Value}).ToArray();info.Children.Add(table);content.Children.Add(Theme.Card(info));
            }
        }
        if(content.Children.Count==0)content.Children.Add(Theme.Card(Theme.Text("No supported setting data was returned for this page. Check Read results. Full settings retains any returned fields.")));
        rendering=false;
    }
    void RenderDiagnostics(Snapshot snapshot)
    {
        var report=Diagnostics.Report(snapshot,"Windows",ReleaseUpdater.CurrentVersion.ToString());
        var box=new StackPanel();box.Children.Add(Theme.Text("Diagnostics report",20));
        box.Children.Add(Theme.Text("Read-only: nothing on the router was changed. Values that could identify you are replaced. Copy it to help add support for more settings.",13,Theme.Muted));
        var text=new TextBox{Text=report,IsReadOnly=true,FontFamily=new FontFamily("Consolas"),FontSize=12,TextWrapping=TextWrapping.NoWrap,AcceptsReturn=true,
            MaxHeight=460,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,Margin=new Thickness(0,12,0,12)};
        box.Children.Add(text);
        box.Children.Add(Theme.Button("Copy report",(_,_)=>{try{Clipboard.SetText(report);status.Text="Diagnostics report copied.";}catch(Exception){status.Text="Could not copy the report.";}},true));
        content.Children.Add(Theme.Card(box));
    }
    void RenderOverview(Snapshot snapshot)
    {
        string Get(string key,string container,string field)=>snapshot.Data.TryGetValue(key,out var data)?Catalog.Text(data[container]?[field]):"Unavailable";
        var cards=new WrapPanel();
        void Tile(string label,string value){var box=new StackPanel{Width=230};box.Children.Add(Theme.Text(label,13,Theme.Muted));var text=Theme.Text(value,21);text.Margin=new Thickness(0,9,0,0);box.Children.Add(text);var card=Theme.Card(box);card.Margin=new Thickness(0,0,14,14);cards.Children.Add(card);}
        var mode=Get("DEVICEOPERMODE_ALL","DEVICEOPERMODE","MODE");Tile("Routing",mode=="DUAL"?"Router · IPv4 + IPv6":mode=="IPV4ONLY"?"Router · IPv4 only":mode=="BRIDGE"?"Bridge mode":mode);
        Tile("Installed firmware",Get("FIRMWARE_ALL","FIRMWARE","SW_VERSION"));Tile("Internet connection",Get("DEVICESTATUS_ALL","DEVICESTATUS","WANSTATUS"));Tile("IPv4 DNS",Get("NETWORKDNS_ALL","NETWORKDNS","DNSIPV4SERVERS"));Tile("IPv6 DNS mode",Get("NETWORKDNS_ALL","NETWORKDNS","DYNAMICV6")=="1"?"Automatic":"Manual / see DNS settings");content.Children.Add(cards);
        var shortcuts=new StackPanel();shortcuts.Children.Add(Theme.Text("Manage your network",21));var row=new WrapPanel{Margin=new Thickness(0,14,0,0)};
        foreach(var id in new[]{"wifi","internet","lan","ports"}){var target=Catalog.Pages.First(p=>p.Id==id);row.Children.Add(Theme.Button(target.Name,(_,_)=>nav.SelectedItem=target));}shortcuts.Children.Add(row);content.Children.Add(Theme.Card(shortcuts));
        content.Children.Add(BuildBypassSection(snapshot));
    }
    Border BuildBypassSection(Snapshot snapshot)
    {
        var box=new StackPanel();box.Children.Add(Theme.Text("Bypass (bridge) mode",20));
        JsonObject? modeData=null;if(snapshot.Data.TryGetValue("DEVICEOPERMODE_ALL",out var data))modeData=data["DEVICEOPERMODE"] as JsonObject;
        var mode=Catalog.Text(modeData?["MODE"]);var known=mode is "DUAL" or "IPV4ONLY" or "BRIDGE";
        var state=Theme.Text(mode=="BRIDGE"?"On · Routing is bypassed":known?"Off · Router mode is active":"Unknown · Refresh to read the router",17);state.Margin=new Thickness(0,10,0,7);box.Children.Add(state);
        box.Children.Add(Theme.Text("Bypass mode changes the router's routing functions and may change its IP address. The app searches for the router automatically; successful recovery is not guaranteed.",13,Theme.Muted));
        var buttons=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(0,14,0,0)};
        var off=Theme.Button("Turn bypass OFF",async(_,_)=>
        {
            if(modeData is null || mode!="BRIDGE")return;var definition=Settings.Definitions.Single(d=>d.Container=="DEVICEOPERMODE");
            var section=new SettingSection(definition,"DEVICEOPERMODE",0,"",Settings.Filter(definition,modeData),"Bypass mode");
            await SaveSectionAsync(section,new Dictionary<string,Func<string>>{["MODE"]=()=>"DUAL"},"MODIFY");
        },true);off.IsEnabled=mode=="BRIDGE";off.ToolTip="Restore router mode with IPv4 and IPv6; a review appears before anything is sent.";
        var on=Theme.Button("Turn bypass ON",async(_,_)=>
        {
            if(modeData is null || mode is not ("DUAL" or "IPV4ONLY"))return;
            var definition=Settings.Definitions.Single(d=>d.Container=="DEVICEOPERMODE");
            var section=new SettingSection(definition,"DEVICEOPERMODE",0,"",Settings.Filter(definition,modeData),"Bypass mode");
            await SaveSectionAsync(section,new Dictionary<string,Func<string>>{["MODE"]=()=>"BRIDGE"},"MODIFY");
        });on.IsEnabled=mode is "DUAL" or "IPV4ONLY";on.ToolTip="Review the loss-of-access warning before enabling bypass. Recovery has not been verified.";
        bypassOff=off;bypassOn=on;buttons.Children.Add(off);buttons.Children.Add(on);box.Children.Add(buttons);return Theme.Card(box);
    }
    void RenderTopology(Snapshot snapshot)
    {
        content.Children.Add(BuildMeshSection(snapshot));
        if(snapshot.Data.TryGetValue("NETWORKMAP_ALL",out var data) && data["HNC"] is JsonObject root)
        {
            TreeViewItem Node(JsonObject node,int depth)
            {
                var label=Catalog.Text(node["text"]);if(label.Length==0)label="Network node";var details=node["data"] as JsonObject;
                if(details is not null){var count=Catalog.Text(details["numClients"]);var channel=Catalog.Text(details["channel"]);if(count.Length>0)label+=" · "+count+" clients";if(channel.Length>0)label+=" · channel "+channel;}
                var item=new TreeViewItem{Header=label,IsExpanded=depth<3,Margin=new Thickness(0,5,0,5)};
                if(depth<12 && node["children"] is JsonArray children)foreach(var child in children.OfType<JsonObject>())item.Items.Add(Node(child,depth+1));return item;
            }
            var tree=new TreeView{BorderThickness=new Thickness(0),MaxHeight=500};tree.Items.Add(Node(root,0));content.Children.Add(Theme.Card(tree));
        }
        var table=GridFor(("Information","Label","*"),("Value","Value","*"));table.MaxHeight=350;table.ItemsSource=snapshot.Rows.Where(r=>r.Source!="NETWORKMAP_ALL").Select(r=>new{Label=Humanize(r.Field),r.Value}).ToArray();content.Children.Add(Theme.Card(table));
    }
    sealed record MeshNode(string Serial,string Model,string WanMac,string BackhaulMac,string State);
    static JsonObject? MeshStatus(Snapshot snapshot)=>snapshot.Data.TryGetValue("AUTO_WOBA_SAT_STATUS_ALL",out var data)?data["AUTO_WOBA_SAT_STATUS"] as JsonObject:null;
    static List<MeshNode> MeshNodes(JsonObject? status)
    {
        var nodes=new List<MeshNode>();
        if(status?["SAT_LIST"] is not JsonArray array)return nodes;
        foreach(var item in array.OfType<JsonObject>())
            nodes.Add(new(Catalog.Text(item["MAX_SERIAL_NO"]),Catalog.Text(item["MAX_MODEL_NO"]),Catalog.Text(item["MAX_WAN_MAC"]),Catalog.Text(item["MAX_WiFi_MAC_BH"]),Catalog.Text(item["SAT_STATE"])));
        return nodes;
    }
    static string? TopologyFastUpdate(Snapshot snapshot)
    {
        if(!snapshot.Data.TryGetValue("CAPABILITIES_ALL",out var data))return null;
        foreach(var entry in data)
            if(entry.Value is JsonObject obj && obj.TryGetPropertyValue("HNC_STATUS",out var value))
            {var text=Catalog.Text(value);return text.Length>0?text:null;}
        return null;
    }
    Border BuildMeshSection(Snapshot snapshot)
    {
        var box=new StackPanel();box.Children.Add(Theme.Text("Mesh nodes",20));
        var status=MeshStatus(snapshot);var enabled=Catalog.Text(status?["ENABLE"])=="1";
        var agent=Catalog.Text(status?["AGENT_STATE"]);var window=Catalog.Text(status?["AGENT_TIMEOUT"]);var nodes=MeshNodes(status);
        var state=Theme.Text(status is null?"Mesh status unavailable · Refresh to read the router":$"Automatic onboarding: {(enabled?"On":"Off")} · Pairing agent: {(agent.Length>0?agent:"unknown")} · Window: {(window.Length>0?window+" s":"unknown")}",17);
        state.Margin=new Thickness(0,10,0,8);box.Children.Add(state);
        box.Children.Add(Theme.Text("The phone app pairs new nodes over Bluetooth. Without it, enable automatic onboarding and open the pairing window, then power on the new node in pairing mode. The node joins the hidden backhaul network and appears below. No cloud account is used.",13,Theme.Muted));
        var grid=GridFor(("Node","Serial","*"),("Model","Model","110"),("WAN MAC","WanMac","165"),("Backhaul MAC","BackhaulMac","165"),("State","State","110"));
        grid.MaxHeight=220;grid.Margin=new Thickness(0,13,0,0);
        grid.ItemsSource=nodes.Select(n=>new{Serial=n.Serial.Length>0?n.Serial:"(hidden)",Model=n.Model,WanMac=n.WanMac,BackhaulMac=n.BackhaulMac,State=n.State}).ToArray();
        box.Children.Add(grid);
        var buttons=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(0,14,0,0)};
        var add=Theme.Button("Add a mesh node…",async(_,_)=>await AddMeshNodeAsync(snapshot),true);add.IsEnabled=client is not null && !testMode;
        var stop=Theme.Button("Stop pairing window",async(_,_)=>await StopMeshPairingAsync());stop.IsEnabled=agent.Length>0 && agent!="0";
        var refreshNodes=Theme.Button("Refresh nodes",async(_,_)=>await RefreshAsync(false));
        var topology=Theme.Button(TopologyFastUpdate(snapshot)=="1"?"Turn fast topology updates off":"Turn fast topology updates on",async(_,_)=>await ToggleTopologyAsync(snapshot));topology.IsEnabled=TopologyFastUpdate(snapshot) is not null;
        buttons.Children.Add(add);buttons.Children.Add(stop);buttons.Children.Add(refreshNodes);buttons.Children.Add(topology);
        box.Children.Add(buttons);return Theme.Card(box);
    }
    async Task AddMeshNodeAsync(Snapshot snapshot)
    {
        if(client is null || busy || testMode)return;
        var status=MeshStatus(snapshot);
        var currentTimeout=int.TryParse(Catalog.Text(status?["AGENT_TIMEOUT"]),out var parsed)&&parsed>0?parsed:300;
        var dialog=new Window{Title="Add a mesh node",Owner=this,Width=660,Height=480,WindowStartupLocation=WindowStartupLocation.CenterOwner,FontSize=14};
        var panel=new StackPanel{Margin=new Thickness(22)};panel.Children.Add(Theme.Text("Add a mesh node",22));
        var steps=Theme.Text("1. Power on the new node and wait for its status light to enter pairing mode (see its quick start guide).\n2. Choose how long the router should search for it.\n3. Start the pairing window and watch for the node to appear.",13,Theme.Muted);
        steps.Margin=new Thickness(0,10,0,0);panel.Children.Add(steps);
        var timeoutRow=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(0,18,0,0)};
        timeoutRow.Children.Add(Theme.Text("Pairing window (seconds)  "));var timeoutBox=new TextBox{Text=currentTimeout.ToString(),Width=110};timeoutRow.Children.Add(timeoutBox);panel.Children.Add(timeoutRow);
        var log=Theme.Text("Not started.",13,Theme.Muted);log.Margin=new Thickness(0,14,0,0);panel.Children.Add(log);
        var actions=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(0,16,0,0)};
        var start=Theme.Button("Start pairing window",(_,_)=>{},true);var stop=Theme.Button("Stop pairing window",(_,_)=>{});stop.IsEnabled=false;var close=Theme.Button("Close",(_,_)=>dialog.Close());
        actions.Children.Add(start);actions.Children.Add(stop);actions.Children.Add(close);panel.Children.Add(actions);
        dialog.Content=new ScrollViewer{Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        var baseline=MeshNodes(status).Select(n=>n.Serial).Where(s=>s.Length>0).ToHashSet(StringComparer.Ordinal);
        var router=client;
        start.Click+=async(_,_)=>
        {
            if(busy)return;
            if(!int.TryParse(timeoutBox.Text.Trim(),out var seconds)||seconds is <30 or >3600){MessageBox.Show(dialog,"Use a pairing window between 30 and 3600 seconds.","Pairing window",MessageBoxButton.OK,MessageBoxImage.Warning);return;}
            if(MessageBox.Show(dialog,$"Open the pairing window for {seconds} seconds and enable automatic onboarding?\n\nThe router will search for a new node. Existing mesh nodes are not changed.","Start mesh pairing",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
            start.IsEnabled=false;log.Foreground=Theme.Muted;log.Text="Enabling automatic onboarding…";SetBusy(true);
            try
            {
                await router.SendActionAsync("AUTO_WOBA",new JsonObject{["ENABLE"]="1",["TIMEOUT"]=seconds.ToString()},cancellation.Token);
                log.Text="Opening the pairing window…";
                await router.SendActionAsync("OB_SOBA_STATE",new JsonObject{["SET_STATE"]="1"},cancellation.Token);
                log.Text="Pairing window open. Searching for a new node…";stop.IsEnabled=true;StartMeshPolling(log,baseline);
            }
            catch(Exception ex){log.Text=FriendlyError(ex);MessageBox.Show(dialog,log.Text,"Mesh pairing",MessageBoxButton.OK,MessageBoxImage.Information);start.IsEnabled=true;}
            finally{SetBusy(false);}
        };
        stop.Click+=async(_,_)=>
        {
            stop.IsEnabled=false;
            try{await router.SendActionAsync("OB_SOBA_STATE",new JsonObject{["SET_STATE"]="0"},cancellation.Token);log.Text="Pairing window closed.";}
            catch(Exception ex){log.Text=FriendlyError(ex);}
            StopMeshPolling();start.IsEnabled=true;
        };
        dialog.Closed+=(_,_)=>StopMeshPolling();
        dialog.ShowDialog();await RefreshAsync(false);
    }
    async Task StopMeshPairingAsync()
    {
        if(client is null || busy || testMode)return;
        if(MessageBox.Show(this,"Stop the mesh pairing window? The router will stop searching for new nodes.","Stop pairing",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        SetBusy(true);
        try{await client.SendActionAsync("OB_SOBA_STATE",new JsonObject{["SET_STATE"]="0"},cancellation.Token);status.Text="Pairing window stopped.";}
        catch(Exception ex){status.Text=FriendlyError(ex);MessageBox.Show(this,status.Text,"Stop pairing",MessageBoxButton.OK,MessageBoxImage.Information);}
        finally{SetBusy(false);}
        await RefreshAsync(false);
    }
    async Task ToggleTopologyAsync(Snapshot snapshot)
    {
        if(client is null || busy || testMode)return;
        var current=TopologyFastUpdate(snapshot);
        if(current is null){MessageBox.Show(this,"The firmware did not return the fast-topology state. Refresh the page first.","Fast topology updates",MessageBoxButton.OK,MessageBoxImage.Information);return;}
        var target=current=="1"?"0":"1";
        if(MessageBox.Show(this,$"Turn fast topology updates {(target=="1"?"on":"off")}?\n\nFaster topology reporting can increase management traffic.","Fast topology updates",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        SetBusy(true);
        try{await client.SendActionAsync("TOPOLOGY_UPDATE",new JsonObject{["ENABLE"]=target},cancellation.Token);status.Text="Fast topology update changed.";}
        catch(Exception ex){status.Text=FriendlyError(ex);MessageBox.Show(this,status.Text,"Fast topology updates",MessageBoxButton.OK,MessageBoxImage.Information);}
        finally{SetBusy(false);}
        await RefreshAsync(false);
    }
    void StartMeshPolling(TextBlock log,HashSet<string> baseline)
    {
        StopMeshPolling();meshPoll=new DispatcherTimer{Interval=TimeSpan.FromSeconds(4)};
        meshPoll.Tick+=async(_,_)=>
        {
            if(client is null){StopMeshPolling();return;}
            try
            {
                var reply=await client.ReadAsync("AUTO_WOBA_SAT_STATUS_ALL",cancellation.Token);
                var status=reply["AUTO_WOBA_SAT_STATUS"] as JsonObject;var nodes=MeshNodes(status);var agent=Catalog.Text(status?["AGENT_STATE"]);
                var fresh=nodes.Where(n=>n.Serial.Length>0 && !baseline.Contains(n.Serial)).ToList();
                if(fresh.Count>0){log.Foreground=Theme.Blue;log.Text="New node detected: "+string.Join(", ",fresh.Select(n=>n.Serial+(n.Model.Length>0?" ("+n.Model+")":"")))+". Close this window and refresh the mesh page to review it.";}
                else log.Text=$"Pairing agent: {(agent.Length>0?agent:"unknown")} · {nodes.Count} node(s) known · still searching…";
            }
            catch(Exception){/* transient read failures while the window is open are not fatal */}
        };
        meshPoll.Start();
    }
    void StopMeshPolling(){meshPoll?.Stop();meshPoll=null;}
    Border BuildSection(SettingSection section,bool adding=false)
    {
        var stack=new StackPanel();stack.Children.Add(Theme.Text(section.Title,20));
        var getters=new Dictionary<string,Func<string>>();var controls=new Dictionary<string,Control>();
        foreach(var field in section.Definition.Fields)
        {
            if(!adding && !section.Baseline.ContainsKey(field.Key) && field.Kind!="password")continue;
            var old=Catalog.Text(section.Baseline[field.Key]);var row=new Grid{Margin=new Thickness(0,16,0,0)};row.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(235)});row.ColumnDefinitions.Add(new ColumnDefinition());var label=Theme.Text(field.Label);label.VerticalAlignment=VerticalAlignment.Center;row.Children.Add(label);
            Control editor;Func<string> getter;
            if(field.Kind=="toggle")
            {
                var known=Settings.TryToggle(old,out var enabled);
                var check=new CheckBox{Content="Enabled",IsThreeState=!known,IsChecked=known?enabled:null,VerticalAlignment=VerticalAlignment.Center};check.Checked+=MarkDirty;check.Unchecked+=MarkDirty;check.Indeterminate+=MarkDirty;editor=check;getter=()=>check.IsChecked==true?"1":check.IsChecked==false?"0":old;
            }
            else if(field.Kind is "choice" or "channel")
            {
                var combo=new ComboBox{ItemsSource=field.Kind=="channel"?Settings.ChannelChoices(section.Container,old):field.Choices,SelectedValuePath="Value",SelectedValue=old,MinWidth=230};combo.SelectionChanged+=(_,_)=>{if(!rendering)dirty=true;};editor=combo;getter=()=>combo.SelectedValue as string??old;
            }
            else if(field.Kind=="password")
            {
                var password=new PasswordBox{Padding=new Thickness(9,7,9,7)};password.PasswordChanged+=(_,_)=>{if(!rendering)dirty=true;};editor=password;getter=()=>password.Password;
            }
            else if(field.Kind is "dns4" or "dns6")
            {
                var parts=old.Split(',');var first=new TextBox{Text=parts[0],ToolTip="Primary DNS server",MinWidth=120};var second=new TextBox{Text=parts.Length>1?parts[1]:"",ToolTip="Secondary DNS server (optional)",MinWidth=120};first.TextChanged+=MarkDirty;second.TextChanged+=MarkDirty;
                var pair=new Grid();pair.ColumnDefinitions.Add(new ColumnDefinition());pair.ColumnDefinitions.Add(new ColumnDefinition());second.Margin=new Thickness(8,0,0,0);Grid.SetColumn(second,1);pair.Children.Add(first);pair.Children.Add(second);editor=new ContentControl{Content=pair};getter=()=>string.Join(',',new[]{first.Text.Trim(),second.Text.Trim()}.Where(s=>s.Length>0));
            }
            else{var text=new TextBox{Text=old};text.TextChanged+=MarkDirty;editor=text;getter=()=>text.Text.Trim();}
            getters[field.Key]=getter;controls[field.Key]=editor;Grid.SetColumn(editor,1);row.Children.Add(editor);stack.Children.Add(row);
            if(field.Hint.Length>0){var hint=Theme.Text(field.Hint,12,Theme.Muted);hint.Margin=new Thickness(235,5,0,0);stack.Children.Add(hint);}
        }
        if(section.Container=="NETWORKDNS")foreach(var family in new[]{"4","6"})
        {
            if(controls.TryGetValue("DYNAMICV"+family,out var control) && control is ComboBox combo && controls.TryGetValue("DNSIPV"+family+"SERVERS",out var servers))
            {void Update()=>servers.IsEnabled=(combo.SelectedValue as string)=="0";combo.SelectionChanged+=(_,_)=>Update();Update();}
        }
        var actions=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(0,20,0,0)};
        actions.Children.Add(Theme.Button(adding?"Add rule":"Save changes",async(_,_)=>await SaveSectionAsync(section,getters,adding?"ADD":"MODIFY"),true));
        if(section.Definition.Collection&&!adding)actions.Children.Add(Theme.Button("Remove rule",async(_,_)=>await SaveSectionAsync(section,getters,"DELETE")));
        stack.Children.Add(actions);return Theme.Card(stack);
    }
    void MarkDirty(object sender,RoutedEventArgs e){if(!rendering)dirty=true;}
    async Task SaveSectionAsync(SettingSection section,Dictionary<string,Func<string>> getters,string operation)
    {
        if(client is null || busy || testMode)return;SetBusy(true);status.Text="Checking the current settings before saving…";
        try
        {
            var edits=operation=="DELETE"?new Dictionary<string,string>():getters.ToDictionary(kv=>kv.Key,kv=>kv.Value());
            var plan=await client.PrepareAsync(section,edits,operation,cancellation.Token);
            var enablingBypass=plan.Container=="DEVICEOPERMODE" && Catalog.Text(plan.Expected["MODE"])=="BRIDGE";
            if(MessageBox.Show(this,plan.Preview+"\n\nApply this change to the selected router?",enablingBypass?"Enable bypass: management access may be lost":"Review settings change",MessageBoxButton.YesNo,enablingBypass?MessageBoxImage.Warning:MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes){status.Text="Save cancelled; no update was sent.";return;}
            status.Text="Saving the reviewed change…";var message=await client.ApplyAsync(plan,cancellation.Token);dirty=false;status.Text=message;
            MessageBox.Show(this,message,"Save result",MessageBoxButton.OK,MessageBoxImage.Information);
        }
        catch(Exception ex){status.Text=FriendlyError(ex);MessageBox.Show(this,status.Text,"Setting not verified",MessageBoxButton.OK,MessageBoxImage.Information);}
        finally{SetBusy(false);}
        if(!dirty)await RefreshAsync(false);
    }
    void ExportCoverage()
    {
        try
        {
            var directory=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"ArrisControl","Reports");Directory.CreateDirectory(directory);
            var file=Path.Combine(directory,$"coverage-{DateTime.UtcNow:yyyyMMddTHHmmssfffZ}.json");
            var report=new{ApplicationVersion=ReleaseUpdater.CurrentVersion.ToString(),RawValuesSaved=false,Pages=snapshots.Values.Select(s=>new{s.Page.Id,s.Time,s.Reads,Fields=s.Rows.Select(r=>new{r.Field,r.Source}).Distinct()})};
            File.WriteAllText(file,JsonSerializer.Serialize(report,new JsonSerializerOptions{WriteIndented=true}));status.Text="Coverage report saved: "+file;
        }
        catch(IOException){status.Text="Could not save the coverage report.";}
    }
    async Task CheckUpdatesAsync()
    {
        if(busy || !DiscardEdits())return;SetBusy(true);status.Text="Checking GitHub releases…";
        try
        {
            var release=await ReleaseUpdater.CheckAsync(cancellation.Token);
            if(release is null){status.Text="This version is up to date. Local router access is unchanged.";return;}
            if(MessageBox.Show(this,$"Version {release.Version} is available from HoodNewsSanaa/Arris-Control. Download, verify, and restart the app?","Application update",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes){status.Text="Update available; installation deferred.";return;}
            status.Text="Downloading and verifying the application update…";var staged=await ReleaseUpdater.DownloadAsync(release,cancellation.Token);
            ReleaseUpdater.StartApply(staged);dirty=false;Close();
        }
        catch(Exception ex){status.Text=ex is RouterException?ex.Message:"Could not check or download an update. The current app remains usable.";}
        finally{SetBusy(false);}
    }
    public void LoadFixture(string mode="DUAL")
    {
        page=Catalog.Pages.First(p=>p.Id=="internet");title.Text=page.Name;description.Text=page.Description;
        changingSelection=true;nav.SelectedItem=page;changingSelection=false;status.Text="Example data · No router requests";
        var data=new Dictionary<string,JsonObject>{["NETWORKDNS_ALL"]=JsonNode.Parse("{\"STATUS\":\"OK\",\"NETWORKDNS\":{\"DYNAMICV4\":\"0\",\"DNSIPV4SERVERS\":\"8.8.8.8,1.1.1.1\",\"DYNAMICV6\":\"1\",\"DNSIPV6SERVERS\":\"0.0.0.0,0.0.0.0\"}}")!.AsObject(),["DEVICEOPERMODE_ALL"]=JsonNode.Parse("{\"STATUS\":\"OK\",\"DEVICEOPERMODE\":{\"MODE\":\"DUAL\"}}")!.AsObject()};
        data["DEVICEOPERMODE_ALL"]["DEVICEOPERMODE"]!["MODE"]=mode;
        current=new(page,data,[new("NETWORKDNS_ALL",200,"OK",DateTimeOffset.Now,true)],data.SelectMany(kv=>Catalog.Flatten(kv.Value,kv.Key)).ToList(),DateTimeOffset.Now);snapshots[page.Id]=current;Render(current);
    }
    public void VerifyFixture(){var mode=Catalog.Text(current!.Data["DEVICEOPERMODE_ALL"]["DEVICEOPERMODE"]?["MODE"]);if(content.Children.Count<2 || fullGrid.Items.Count<5 || tabs.Items.Count!=2 || bypassOn?.IsEnabled!=(mode is "DUAL" or "IPV4ONLY") || bypassOff?.IsEnabled!=(mode=="BRIDGE"))throw new InvalidOperationException("Native UI/bypass binding failed.");}
    public void LoadMeshFixture()
    {
        var mesh=Catalog.Pages.First(p=>p.Id=="mesh");page=mesh;title.Text=mesh.Name;description.Text=mesh.Description;
        changingSelection=true;nav.SelectedItem=mesh;changingSelection=false;status.Text="Example data · No router requests";
        var data=new Dictionary<string,JsonObject>{
            ["AUTO_WOBA_SAT_STATUS_ALL"]=JsonNode.Parse("{\"STATUS\":\"OK\",\"AUTO_WOBA_SAT_STATUS\":{\"ENABLE\":\"1\",\"AGENT_TIMEOUT\":\"300\",\"AGENT_STATE\":\"Idle\",\"SAT_LIST\":[{\"MAX_SERIAL_NO\":\"SATTEST0001\",\"MAX_MODEL_NO\":\"W30\",\"MAX_WAN_MAC\":\"60:D2:48:00:00:01\",\"MAX_WiFi_MAC_BH\":\"60:D2:48:00:00:02\",\"SAT_STATE\":\"Connected\"}]}}")!.AsObject(),
            ["CAPABILITIES_ALL"]=JsonNode.Parse("{\"STATUS\":\"OK\",\"CAPABILITIES\":{\"HNC_STATUS\":\"0\"}}")!.AsObject()};
        current=new(mesh,data,[new("AUTO_WOBA_SAT_STATUS_ALL",200,"OK",DateTimeOffset.Now,true)],data.SelectMany(kv=>Catalog.Flatten(kv.Value,kv.Key)).ToList(),DateTimeOffset.Now);snapshots[mesh.Id]=current;Render(current);
    }
    public void VerifyMeshFixture()
    {
        var titles=content.Children.OfType<Border>().Select(b=>(b.Child as StackPanel)?.Children.OfType<TextBlock>().FirstOrDefault()?.Text).ToArray();
        if(!titles.Contains("Mesh nodes"))throw new InvalidOperationException("Mesh section did not render.");
        if(!content.Children.OfType<Border>().Any(b=>(b.Child as StackPanel)?.Children.OfType<DataGrid>().Any(g=>g.Items.Count==1)==true))throw new InvalidOperationException("Mesh node table did not render the example node.");
    }
}
