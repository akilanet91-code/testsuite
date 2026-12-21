using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Microsoft.Win32;

namespace TestFlow;

public partial class FlowWindow : Window
{
    class NodeView { public Border Box = null!; public TextBlock Title = null!, Name = null!, Sum = null!, Desc = null!, Icon = null!, Check = null!; }

    FlowDoc doc = new();
    readonly Dictionary<int, NodeView> views = new();
    FlowNode? sel, linkFrom, drag;
    Point dragOff, dragStart; bool moved;
    CancellationTokenSource? cts;
    int nextId = 1;

    Brush Res(string k) => (Brush)FindResource(k);
    static Brush B(string hex) => (Brush)new BrushConverter().ConvertFromString(hex)!;
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    MainWindow? _casesWindow;

    /// <summary>The test case list (upload, run all/selected, details, CSV generator) is a sub window of this main window.</summary>
    void TestCases_Click(object s, RoutedEventArgs e)
    {
        if (sel != null) { OpenRunner(sel); return; }   // a node is selected: open its own test case window
        if (_casesWindow == null || !_casesWindow.IsLoaded) { _casesWindow = new MainWindow { Owner = this }; _casesWindow.Show(); }
        else { if (_casesWindow.WindowState == WindowState.Minimized) _casesWindow.WindowState = WindowState.Normal; _casesWindow.Activate(); }
    }

    public FlowWindow()
    {
        InitializeComponent();
        foreach (var (kind, info) in Kinds.All)
        {
            var k = kind;
            var b = new Button { Content = $"{info.Icon}  {info.Title}", HorizontalContentAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 6) };
            b.Click += (_, _) => PaletteAdd(k);
            Palette.Children.Add(b);
        }
        var a = AddNode("CtrlMJob", 40, 40);
        var c = AddNode("ApiCall", 330, 40);
        // no default connection: link nodes manually (right dot -> left dot)
        DrawEdges();
        RefreshAll();
        Log("INFO", "Ready. Click a node to edit it; use Advanced > Import Excel to give that node its own test cases.");
        AppState.CasesImported += OnImported;
        Runner.LogSink = (level, msg) => Dispatcher.Invoke(() => Log(level, msg));
        Closed += (_, _) => { cts?.Cancel(); Runner.LogSink = null; CloseAllRunners(); };
        Closed += (_, _) => AppState.CasesImported -= OnImported;
    }

    void OnImported() => RefreshAll();

    readonly Dictionary<int, MainWindow> runners = new();

    /// <summary>Open (or bring to front) the test case window of this node. Every node has its own window.</summary>
    void OpenRunner(FlowNode n)
    {
        if (!runners.TryGetValue(n.Id, out var w) || !w.IsLoaded)
        {
            w = new MainWindow { Owner = this };
            w.Bind(n.Cases, n);
            int id = n.Id;
            w.Closed += (_, _) => { if (runners.TryGetValue(id, out var cur) && cur == w) runners.Remove(id); };
            // cascade so several node windows do not sit exactly on top of each other
            int k = runners.Count;
            w.WindowStartupLocation = WindowStartupLocation.Manual;
            w.Left = Left + 60 + 30 * (k % 6); w.Top = Top + 80 + 30 * (k % 6);
            runners[n.Id] = w;
            w.Show();
        }
        else
        {
            if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal;
            w.Bind(n.Cases, n);   // refresh title / counts
            w.Activate();
        }
    }

    void CloseRunner(FlowNode n)
    {
        if (runners.Remove(n.Id, out var w)) w.Close();
    }

    void CloseAllRunners()
    {
        foreach (var w in runners.Values.ToList()) w.Close();
        runners.Clear();
    }

    void ImportForNode(FlowNode n)
    {
        var file = AppState.ImportInto(n.Cases);   // only this node's cases are replaced
        if (file == null) return;
        n.ExcelFile = file;
        Log("INFO", $"“{n.Name}”: imported {n.Cases.Count} test cases from {file}");
        Refresh(n); OpenRunner(n); AppState.NotifyImported();
    }

    // ---------- nodes ----------
    void PaletteAdd(string kind)
    {
        int n = doc.Nodes.Count;
        var node = AddNode(kind, 40 + (n % 4) * 290, 40 + (n / 4) * 160);
        DrawEdges(); Select(node);
    }

    FlowNode AddNode(string kind, double x, double y)
    {
        var n = new FlowNode { Id = nextId++, Kind = kind, Name = Kinds.All[kind].Title, Description = Kinds.DefaultDesc(kind), X = x, Y = y };
        foreach (var f in Kinds.All[kind].Fields) n.Props[f] = Kinds.Default(f);
        if (kind == "StubService") { n.Stub.Enabled = true; n.Stub.Format = StubFileService.Formats[^1]; n.Stub.FileName = "stub_{yyyyMMdd_HHmmss}.txt"; }
        doc.Nodes.Add(n); BuildView(n); return n;
    }

    Ellipse Port(string tag, HorizontalAlignment ha) => new()
    {
        Width = 14, Height = 14, Fill = Res("Panel"), Stroke = Res("Mu"), StrokeThickness = 2, Tag = tag,
        HorizontalAlignment = ha, VerticalAlignment = VerticalAlignment.Center, Cursor = Cursors.Cross,
        Margin = ha == HorizontalAlignment.Left ? new Thickness(-9, 0, 0, 0) : new Thickness(0, 0, -9, 0)
    };

    const double NodeW = 250, NodeH = 140;

    void BuildView(FlowNode n)
    {
        var v = new NodeView
        {
            Icon = new TextBlock { FontSize = 16, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            Name = new TextBlock { FontSize = 14, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis },
            Title = new TextBlock { FontSize = 10, Foreground = Res("Mu") },
            Check = new TextBlock { FontSize = 14, VerticalAlignment = VerticalAlignment.Center },
            Desc = new TextBlock { FontSize = 11, Foreground = Res("Mu"), TextTrimming = TextTrimming.CharacterEllipsis },
            Sum = new TextBlock { FontSize = 12, FontWeight = FontWeights.Bold, FontFamily = new FontFamily("Consolas"), TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 6, 0, 0) }
        };
        var iconBox = new Border { Width = 34, Height = 34, CornerRadius = new CornerRadius(8), Background = B("#1E2A55"), Child = v.Icon, Margin = new Thickness(0, 0, 10, 0) };
        var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        titles.Children.Add(v.Name); titles.Children.Add(v.Title);
        var head = new DockPanel { Margin = new Thickness(14, 12, 14, 10) };
        DockPanel.SetDock(iconBox, Dock.Left); DockPanel.SetDock(v.Check, Dock.Right);
        head.Children.Add(iconBox); head.Children.Add(v.Check); head.Children.Add(titles);
        var body = new StackPanel { Margin = new Thickness(14, 10, 14, 10) };
        body.Children.Add(v.Desc); body.Children.Add(v.Sum);
        var stack = new StackPanel();
        stack.Children.Add(head); stack.Children.Add(new Border { Height = 1, Background = Res("Line") }); stack.Children.Add(body);
        var grid = new Grid();
        grid.Children.Add(stack); grid.Children.Add(Port("in", HorizontalAlignment.Left)); grid.Children.Add(Port("out", HorizontalAlignment.Right));
        v.Box = new Border { Width = NodeW, Height = NodeH, CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(2), Background = Res("Card"), Child = grid, Cursor = Cursors.Hand };
        Panel.SetZIndex(v.Box, 5);

        var menu = new ContextMenu();
        var del = new MenuItem { Header = "Delete node" }; del.Click += (_, _) => RemoveNode(n);
        var dis = new MenuItem { Header = "Remove connections" }; dis.Click += (_, _) => { doc.Edges.RemoveAll(e => e.From == n.Id || e.To == n.Id); DrawEdges(); };
        var open = new MenuItem { Header = "Open test cases" }; open.Click += (_, _) => OpenRunner(n);
        menu.Items.Add(open); menu.Items.Add(new Separator()); menu.Items.Add(del); menu.Items.Add(dis); v.Box.ContextMenu = menu;

        v.Box.MouseLeftButtonDown += (_, e) => NodeDown(n, e);
        v.Box.MouseMove += (_, e) => NodeMove(n, e);
        v.Box.MouseLeftButtonUp += (_, _) => NodeUp(n);
        Surface.Children.Add(v.Box); views[n.Id] = v; Place(n); Refresh(n);
    }

    void Place(FlowNode n) { var b = views[n.Id].Box; Canvas.SetLeft(b, n.X); Canvas.SetTop(b, n.Y); }

    void Refresh(FlowNode n)
    {
        var v = views[n.Id]; var k = Kinds.All[n.Kind];
        v.Icon.Text = k.Icon; v.Name.Text = n.Name; v.Title.Text = k.Title.ToUpperInvariant();
        v.Desc.Text = string.IsNullOrWhiteSpace(n.Description) ? Kinds.DefaultDesc(n.Kind) : n.Description;
        v.Sum.Text = n.Stub.Enabled || n.Kind == "StubService" ? $"🧪 STUB → {n.Stub.Format}"
            : n.Cases.Count > 0 ? $"📊 {(n.ExcelFile.Length > 0 ? n.ExcelFile : "cases")} · {n.Cases.Count} rows"
            : n.Props.Values.FirstOrDefault(s => !string.IsNullOrWhiteSpace(s)) ?? "—";
        v.Check.Text = n.Status switch { "passed" => "✅", "failed" => "❌", "running" => "⏳", _ => "" };
        v.Box.BorderBrush = n.Status switch
        {
            "passed" => B("#22C55E"), "failed" => B("#EF4444"), "running" => B("#F59E0B"),
            _ => linkFrom == n ? B("#F59E0B") : sel == n ? Res("Ac") : Res("Line")
        };
        if (sel == n) LastRunTxt.Text = n.LastRun.Length == 0 ? "🕒 Last run: not run yet" : "🕒 Last run: " + n.LastRun;
    }
    void RefreshAll() { foreach (var n in doc.Nodes) Refresh(n); UpdateChip(); }

    void UpdateChip()
    {
        FlowInfo.Text = $"{doc.Nodes.Count} nodes";
        if (sel != null && sel.Cases.Count > 0) ChipTxt.Text = $"📊 {sel.ExcelFile} · {sel.Cases.Count} rows";
        else
        {
            int c = doc.Nodes.Count(x => x.Cases.Count > 0);
            ChipTxt.Text = c == 0 ? "📊 No Excel imported" : $"📊 {c} node(s) with Excel";
        }
    }

    void NodeDown(FlowNode n, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is Ellipse el)
        {
            if ((string)el.Tag == "out") linkFrom = linkFrom == n ? null : n;
            else if (linkFrom != null && linkFrom != n)
            {
                if (!doc.Edges.Any(x => x.From == linkFrom.Id && x.To == n.Id)) doc.Edges.Add(new FlowEdge { From = linkFrom.Id, To = n.Id });
                linkFrom = null; DrawEdges();
            }
            RefreshAll(); e.Handled = true; return;
        }
        if (e.ClickCount == 2) { Select(n); OpenRunner(n); drag = null; e.Handled = true; return; }   // double-click opens the node's test cases
        drag = n; moved = false; dragStart = e.GetPosition(Surface);
        dragOff = new Point(dragStart.X - n.X, dragStart.Y - n.Y);
        views[n.Id].Box.CaptureMouse(); e.Handled = true;
    }
    void NodeMove(FlowNode n, MouseEventArgs e)
    {
        if (drag != n) return;
        var p = e.GetPosition(Surface);
        if ((p - dragStart).Length > 3) moved = true;
        if (!moved) return;
        n.X = Math.Max(0, p.X - dragOff.X); n.Y = Math.Max(0, p.Y - dragOff.Y);
        Place(n); DrawEdges();
    }
    void NodeUp(FlowNode n)
    {
        if (drag != n) return;
        views[n.Id].Box.ReleaseMouseCapture(); drag = null;
        if (!moved) Select(n);
    }
    void Surface_Down(object s, MouseButtonEventArgs e) { linkFrom = null; CloseSide(); }

    void DrawEdges()
    {
        foreach (var p in Surface.Children.OfType<System.Windows.Shapes.Path>().ToList()) Surface.Children.Remove(p);
        foreach (var ed in doc.Edges)
        {
            var a = doc.Nodes.FirstOrDefault(n => n.Id == ed.From); var b = doc.Nodes.FirstOrDefault(n => n.Id == ed.To);
            if (a == null || b == null) continue;
            Point p1 = new(a.X + NodeW, a.Y + NodeH / 2), p2 = new(b.X, b.Y + NodeH / 2);
            double dx = Math.Max(50, Math.Abs(p2.X - p1.X) / 2);
            var f = new PathFigure { StartPoint = p1 };
            f.Segments.Add(new BezierSegment(new Point(p1.X + dx, p1.Y), new Point(p2.X - dx, p2.Y), p2, true));
            Surface.Children.Insert(0, new System.Windows.Shapes.Path
            { Data = new PathGeometry(new[] { f }), Stroke = Res("Mu"), StrokeThickness = 2, IsHitTestVisible = false });
        }
    }

    void RemoveNode(FlowNode n)
    {
        doc.Edges.RemoveAll(e => e.From == n.Id || e.To == n.Id);
        Surface.Children.Remove(views[n.Id].Box); views.Remove(n.Id); doc.Nodes.Remove(n);
        CloseRunner(n);
        if (sel == n) CloseSide();
        DrawEdges();
    }

    // ---------- settings panel ----------
    void Select(FlowNode n) { sel = n; Side.Visibility = Visibility.Visible; BuildSide(n); RefreshAll(); }
    void CloseSide() { sel = null; Side.Visibility = Visibility.Collapsed; RefreshAll(); }
    void CloseSide_Click(object s, RoutedEventArgs e) => CloseSide();
    void DeleteNode_Click(object s, RoutedEventArgs e) { if (sel != null) RemoveNode(sel); }
    void TabP_Click(object s, RoutedEventArgs e) { PropsPanel.Visibility = Visibility.Visible; AdvPanel.Visibility = Visibility.Collapsed; }
    void TabA_Click(object s, RoutedEventArgs e) { PropsPanel.Visibility = Visibility.Collapsed; AdvPanel.Visibility = Visibility.Visible; }

    void AddField(Panel p, string label, string val, Action<string> set, bool multi = false, double minHeight = 64)
    {
        p.Children.Add(new TextBlock { Text = label, Foreground = Res("Mu"), FontSize = 12, Margin = new Thickness(0, 10, 0, 4) });
        var tb = new TextBox { Text = val };
        if (multi) { tb.AcceptsReturn = true; tb.TextWrapping = TextWrapping.Wrap; tb.MinHeight = minHeight; tb.VerticalScrollBarVisibility = ScrollBarVisibility.Auto; }
        tb.TextChanged += (_, _) => set(tb.Text);
        p.Children.Add(tb);
    }

    /// <summary>Text box with a Browse button: a folder (folder = true) or an Excel file.</summary>
    void AddPathField(Panel p, string label, string val, Action<string> set, bool folder)
    {
        p.Children.Add(new TextBlock { Text = label, Foreground = Res("Mu"), FontSize = 12, Margin = new Thickness(0, 10, 0, 4) });
        var tb = new TextBox { Text = val };
        tb.TextChanged += (_, _) => set(tb.Text);
        var btn = new Button { Content = "Browse…", Margin = new Thickness(6, 0, 0, 0) };
        btn.Click += (_, _) =>
        {
            string start = tb.Text.Trim();
            if (start.Length > 0 && !System.IO.Path.IsPathRooted(start)) start = System.IO.Path.Combine(AppContext.BaseDirectory, start);
            if (folder)
            {
                var d = new OpenFolderDialog { Title = "Choose the output folder" };
                if (Directory.Exists(start)) d.InitialDirectory = start;
                if (d.ShowDialog(this) == true) tb.Text = d.FolderName;
            }
            else
            {
                var d = new OpenFileDialog { Filter = "Excel workbook (*.xlsx;*.xls)|*.xlsx;*.xls|All files|*.*", Title = "Choose the spec file" };
                if (d.ShowDialog(this) == true) tb.Text = d.FileName;
            }
        };
        var row = new DockPanel();
        DockPanel.SetDock(btn, Dock.Right); row.Children.Add(btn); row.Children.Add(tb);
        p.Children.Add(row);
    }

    void Section(Panel p, string title) =>
        p.Children.Add(new TextBlock { Text = title, Foreground = Res("Mu"), FontSize = 11, Margin = new Thickness(0, 18, 0, 0) });

    void BuildSide(FlowNode n)
    {
        SideTitle.Text = n.Name; PropsPanel.Children.Clear(); AdvPanel.Children.Clear();
        var k = Kinds.All[n.Kind];

        // action type card
        var card = new Border { CornerRadius = new CornerRadius(10), BorderBrush = Res("Line"), BorderThickness = new Thickness(1), Background = Res("Card"), Padding = new Thickness(12), Margin = new Thickness(0, 4, 0, 0) };
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(new TextBlock { Text = k.Icon, FontSize = 20, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center });
        var col = new StackPanel();
        col.Children.Add(new TextBlock { Text = "Action type", Foreground = Res("Mu"), FontSize = 11 });
        col.Children.Add(new TextBlock { Text = k.Title.ToUpperInvariant(), FontWeight = FontWeights.SemiBold });
        row.Children.Add(col); card.Child = row; PropsPanel.Children.Add(card);

        AddField(PropsPanel, "Node name", n.Name, t => { n.Name = t; SideTitle.Text = t; Refresh(n); });
        AddField(PropsPanel, "Description", n.Description, t => { n.Description = t; Refresh(n); }, multi: true);
        if (n.Kind == "StubService") { n.Stub.Enabled = true; BuildStubUi(PropsPanel, n, true); }
        else foreach (var (title, fields) in Kinds.Layout(n.Kind))
        {
            Section(PropsPanel, title);
            foreach (var f in fields)
                AddField(PropsPanel, Kinds.Label(f), n.Props.GetValueOrDefault(f, ""), t => { n.Props[f] = t; Refresh(n); }, multi: f is "DbQuery" or "DbCheckQuery" or "ExpectedValues" or "ColumnMap" or "FieldLayout");
        }
        if (n.Kind == "TestSuite")
            PropsPanel.Children.Add(new TextBlock { Text = "Runs this node’s own Excel test cases (Advanced > Import Excel); passes only if all pass.", Foreground = Res("Mu"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 0) });

        // advanced
        Section(AdvPanel, "EXECUTION");
        AddField(AdvPanel, "Retry count", n.Retry.ToString(), t => { if (int.TryParse(t, out var v)) n.Retry = v; });
        AddField(AdvPanel, "Retry delay (ms)", n.RetryDelayMs.ToString(), t => { if (int.TryParse(t, out var v)) n.RetryDelayMs = v; });
        AddField(AdvPanel, "Timeout (ms)", n.TimeoutMs.ToString(), t => { if (int.TryParse(t, out var v)) n.TimeoutMs = v; });
        AddField(AdvPanel, "Run condition (e.g. previous passed / previous failed)", n.RunCondition, t => n.RunCondition = t);
        Section(AdvPanel, "ERROR HANDLING");
        var cb = new ComboBox { ItemsSource = new[] { "Stop flow", "Continue" }, SelectedItem = n.OnFailure, Margin = new Thickness(0, 4, 0, 0) };
        cb.SelectionChanged += (_, _) => { if (cb.SelectedItem is string s2) n.OnFailure = s2; };
        AdvPanel.Children.Add(cb);
        if (n.Kind != "StubService") BuildStubUi(AdvPanel, n, false);   // other nodes: optional stub in Advanced

        Section(AdvPanel, "TEST CASES (this node only)");
        var info = new TextBlock { Foreground = Res("Mu"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 6),
            Text = n.Cases.Count > 0 ? $"{n.ExcelFile} – {n.Cases.Count} rows" : "No Excel imported yet" };
        AdvPanel.Children.Add(info);
        var imp = new Button { Content = "⬆ Import Excel test cases…", Margin = new Thickness(0) };
        imp.Click += (_, _) => { ImportForNode(n); info.Text = n.Cases.Count > 0 ? $"{n.ExcelFile} – {n.Cases.Count} rows" : "No Excel imported yet"; };
        AdvPanel.Children.Add(imp);
        var show = new Button { Content = "📊 Open test cases window", Margin = new Thickness(0, 8, 0, 0) };
        show.Click += (_, _) => OpenRunner(n);
        AdvPanel.Children.Add(show);
    }

    /// <summary>Stub service settings. dedicated = the node is a "Stub service" node (always on, shown in Properties); otherwise an optional section of the Advanced tab.</summary>
    void BuildStubUi(Panel P, FlowNode n, bool dedicated)
    {
        Section(P, dedicated ? "FILE TO GENERATE" : "STUB SERVICE (generate a file or answer MQ requests instead of running this node)");
        var st = n.Stub;
        if (!dedicated)
        {
            var en = new CheckBox { Content = "Enable stub service for this node", IsChecked = st.Enabled, Foreground = Res("Tx"), Margin = new Thickness(0, 6, 0, 0) };
            en.Checked += (_, _) => { st.Enabled = true; Refresh(n); }; en.Unchecked += (_, _) => { st.Enabled = false; Refresh(n); };
            P.Children.Add(en);
        }
        AddPathField(P, "Output folder: where the file is saved; MQ stub: where requests and replies are saved (relative = exe folder)", st.Folder, t => st.Folder = t, folder: true);
        var fileName = new StackPanel(); P.Children.Add(fileName);
        AddField(fileName, "File name  ({yyyyMMdd_HHmmss} = date/time, {var:x} = saved value)", st.FileName, t => st.FileName = t);
        P.Children.Add(new TextBlock { Text = "File format", Foreground = Res("Mu"), FontSize = 12, Margin = new Thickness(0, 10, 0, 4) });
        var fmt = new ComboBox { ItemsSource = StubFileService.Formats, SelectedItem = st.Format };
        fmt.SelectionChanged += (_, _) => { if (fmt.SelectedItem is string f) st.Format = f; };
        P.Children.Add(fmt);
        var simple = new StackPanel(); var spec = new StackPanel(); var mq = new StackPanel(); var api = new StackPanel();
        P.Children.Add(simple); P.Children.Add(spec); P.Children.Add(mq); P.Children.Add(api);
        void ShowFormat()
        {
            bool a4 = st.Format.StartsWith("AS400"), isMq = st.Format == MqStubService.Format, isApi = st.Format == ApiMockService.Format;
            spec.Visibility = a4 ? Visibility.Visible : Visibility.Collapsed;
            mq.Visibility = isMq ? Visibility.Visible : Visibility.Collapsed;
            api.Visibility = isApi ? Visibility.Visible : Visibility.Collapsed;
            simple.Visibility = a4 || isMq || isApi ? Visibility.Collapsed : Visibility.Visible;
            fileName.Visibility = isMq || isApi ? Visibility.Collapsed : Visibility.Visible;
        }
        AddPathField(mq, "Queue folder: requests are read from its sub folder request (the stub REMOVES them), replies are written to reply as <request file>.reply.xml", st.MqFolder, t => st.MqFolder = t, folder: true);
        AddPathField(mq, "Reply file (.xlsx): Name, Request, Match, Response, Copy, DelaySeconds (Request / Response: XML or a file name)", st.MqReplyFile, t => st.MqReplyFile = t, folder: false);
        AddField(mq, "Reply sheet name", st.MqReplySheet, t => st.MqReplySheet = t);
        mq.Children.Add(new TextBlock { Text = "Message encoding", Foreground = Res("Mu"), FontSize = 12, Margin = new Thickness(0, 10, 0, 4) });
        var mqEnc = new ComboBox { ItemsSource = As400StubWriter.Encodings, SelectedItem = st.MqEncoding };
        mqEnc.SelectionChanged += (_, _) => { if (mqEnc.SelectedItem is string x) st.MqEncoding = x; };
        mq.Children.Add(mqEnc);
        AddField(mq, "Requests to wait for (0 = answer in the background until the run ends)", st.MqRequestCount.ToString(), t => { if (int.TryParse(t, out var v)) st.MqRequestCount = v; });
        AddField(mq, "Fail if no request for (seconds), when waiting for requests", st.MqIdleSeconds.ToString(), t => { if (int.TryParse(t, out var v)) st.MqIdleSeconds = v; });
        AddField(api, "Listen address (e.g. http://localhost:8080/ ; another host name needs administrator rights). Saved as {var:<Save as>} for later nodes", st.ApiPrefix, t => st.ApiPrefix = t);
        AddPathField(api, "Routes file (.xlsx): Name, Method, Path, Match, Status, ContentType, Headers, Response, DelaySeconds (Response: JSON / XML / text, or a file name)", st.ApiRoutesFile, t => st.ApiRoutesFile = t, folder: false);
        AddField(api, "Routes sheet name", st.ApiRoutesSheet, t => st.ApiRoutesSheet = t);
        AddField(api, "Calls to wait for (0 = answer in the background until the run ends)", st.ApiRequestCount.ToString(), t => { if (int.TryParse(t, out var v)) st.ApiRequestCount = v; });
        AddField(api, "Fail if no call for (seconds), when waiting for calls", st.ApiIdleSeconds.ToString(), t => { if (int.TryParse(t, out var v)) st.ApiIdleSeconds = v; });
        fmt.SelectionChanged += (_, _) => { ShowFormat(); Refresh(n); };

        AddField(simple, "Delimiter (Delimited only: comma / pipe / tab / semicolon / tilde / any text)", st.Delimiter, t => st.Delimiter = t);
        var hh = new CheckBox { Content = "First line is a header", IsChecked = st.HasHeader, Foreground = Res("Tx"), Margin = new Thickness(0, 10, 0, 0) };
        hh.Checked += (_, _) => st.HasHeader = true; hh.Unchecked += (_, _) => st.HasHeader = false;
        simple.Children.Add(hh);
        AddField(simple, "Number of rows", st.Rows.ToString(), t => { if (int.TryParse(t, out var v)) st.Rows = v; });
        AddField(simple, "Columns: NAME=generator, one per line (fixed width: NAME=generator@length)", st.Columns, t => st.Columns = t, multi: true);
        simple.Children.Add(new TextBlock { Foreground = Res("Mu"), FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0),
            Text = "Generators: seq:1 · int:1-100 · decimal:0-500:2 · date:2024-01-01..2024-12-31:yyyy-MM-dd · choice:A|B|C · const:X · text:8 · name · email · bool · guid" });

        // AS400: fixed records from a spec workbook, data from a DB SELECT
        AddPathField(spec, "Spec file (.xlsx): your FSD sheet (Header / Detail / Trailer tables) or a Mapping sheet", st.SpecFile, t => st.SpecFile = t, folder: false);
        AddField(spec, "Spec sheet name (e.g. UT_RIM_APPL; blank / Mapping = first sheet)", st.SpecSheet, t => st.SpecSheet = t);
        AddField(spec, "SQL SELECT (SQL Server, optional): write it here. Each Detail field is filled from the result column named in the spec's “DB Column”. Blank = generated values", st.DbQuery, t => st.DbQuery = t, multi: true, minHeight: 160);
        AddField(spec, "Column map (optional): FIELD=DB_COLUMN, one per line. Maps a spec field to a SELECT column; overrides the spec's “DB Column”", st.ColumnMap, t => st.ColumnMap = t, multi: true, minHeight: 90);
        var dp = new CheckBox { Content = "Write a decimal point in 9(n,m) fields (default: implied, digits only)", IsChecked = st.ExplicitDecimalPoint, Foreground = Res("Tx"), Margin = new Thickness(0, 10, 0, 0) };
        dp.Checked += (_, _) => st.ExplicitDecimalPoint = true; dp.Unchecked += (_, _) => st.ExplicitDecimalPoint = false;
        spec.Children.Add(dp);
        AddField(spec, "Max DB rows (0 = all)   ·   rows to generate when there is no SELECT:", st.MaxRows.ToString(), t => { if (int.TryParse(t, out var v)) st.MaxRows = v; });
        AddField(spec, "Rows to generate (no SELECT)", st.Rows.ToString(), t => { if (int.TryParse(t, out var v)) st.Rows = v; });
        spec.Children.Add(new TextBlock { Text = "Encoding", Foreground = Res("Mu"), FontSize = 12, Margin = new Thickness(0, 10, 0, 4) });
        var enc = new ComboBox { ItemsSource = As400StubWriter.Encodings, SelectedItem = st.Encoding };
        enc.SelectionChanged += (_, _) => { if (enc.SelectedItem is string x) st.Encoding = x; };
        spec.Children.Add(enc);
        spec.Children.Add(new TextBlock { Text = "Record end", Foreground = Res("Mu"), FontSize = 12, Margin = new Thickness(0, 10, 0, 4) });
        var term = new ComboBox { ItemsSource = As400StubWriter.Terminators, SelectedItem = st.RecordTerminator };
        term.SelectionChanged += (_, _) => { if (term.SelectedItem is string x) st.RecordTerminator = x; };
        spec.Children.Add(term);
        AddField(spec, "Record length (0 = end of the last spec column)", st.RecordLength.ToString(), t => { if (int.TryParse(t, out var v)) st.RecordLength = v; });
        AddField(spec, "Header record (blank = from the spec's Header table), e.g. HDR{date:yyyyMMdd}", st.HeaderRecord, t => st.HeaderRecord = t);
        AddField(spec, "Trailer record (blank = from the spec's Trailer table), e.g. TRL{count:6}", st.TrailerRecord, t => st.TrailerRecord = t);
        ShowFormat();
        AddField(P, "Seed (blank = different data each run; a number = same data each run)", st.Seed, t => st.Seed = t);
        AddField(P, "Simulated delay (seconds)", st.DelaySeconds.ToString(), t => { if (int.TryParse(t, out var v)) st.DelaySeconds = v; });
        AddField(P, "Save created file path as variable (use {var:name} in later nodes)", st.SaveAs, t => st.SaveAs = t);
    }

    // ---------- Excel / save / load ----------
    void Import_Click(object s, RoutedEventArgs e)
    {
        if (sel == null) { MessageBox.Show("Click a node first. Each node keeps its own Excel test cases."); return; }
        ImportForNode(sel);
    }

    void Save_Click(object s, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog { Filter = "TestFlow flow (*.json)|*.json", FileName = "flow.json" };
        if (dlg.ShowDialog() == true) File.WriteAllText(dlg.FileName, JsonSerializer.Serialize(doc, Json));
    }
    void Load_Click(object s, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = "TestFlow flow (*.json)|*.json" };
        if (dlg.ShowDialog() != true) return;
        try
        {
            var d = JsonSerializer.Deserialize<FlowDoc>(File.ReadAllText(dlg.FileName)) ?? new FlowDoc();
            CloseAllRunners(); Surface.Children.Clear(); views.Clear(); doc = d; sel = linkFrom = null; Side.Visibility = Visibility.Collapsed;
            nextId = d.Nodes.Count == 0 ? 1 : d.Nodes.Max(n => n.Id) + 1;
            foreach (var n in d.Nodes) BuildView(n);
            DrawEdges();
        }
        catch (Exception ex) { MessageBox.Show("Load failed: " + ex.Message); }
    }

    // ---------- running ----------
    void Log(string level, string msg)
    {
        var tb = new TextBlock
        {
            Text = $"{DateTime.Now:HH:mm:ss}  {level}  {msg}", FontFamily = new FontFamily("Consolas"),
            Foreground = level == "PASS" ? B("#22C55E") : level == "FAIL" ? B("#EF4444") : Res("Mu")
        };
        LogBox.Items.Add(tb); LogBox.ScrollIntoView(tb);
    }

    static TestCase ToTestCase(FlowNode n)
    {
        var tc = new TestCase { Name = n.Name, Type = n.Kind, TimeoutSeconds = Math.Max(1, n.TimeoutMs / 1000) };
        foreach (var kv in n.Props)
        {
            var p = typeof(TestCase).GetProperty(kv.Key);
            if (p == null || string.IsNullOrEmpty(kv.Value)) continue;
            if (p.PropertyType == typeof(int)) p.SetValue(tc, int.TryParse(kv.Value, out var i) ? i : 0);
            else if (p.PropertyType == typeof(string)) p.SetValue(tc, kv.Value);
        }
        return tc;
    }

    async Task<bool> ExecNodeAsync(FlowNode n, CancellationToken ct)
    {
        n.Status = "running"; Refresh(n); Log("INFO", $"Running “{n.Name}”");
        bool ok = false;
        if ((n.Stub.Enabled || n.Kind == "StubService") && n.Stub.Format == ApiMockService.Format)
        {
            try { ok = await StartApiAsync(n, ct); }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { Log("FAIL", "Stub service failed: " + ex.Message); }
        }
        else if ((n.Stub.Enabled || n.Kind == "StubService") && n.Stub.Format == MqStubService.Format)
        {
            try { ok = await StartMqAsync(n, ct); }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { Log("FAIL", "Stub service failed: " + ex.Message); }
        }
        else if (n.Stub.Enabled || n.Kind == "StubService")
        {
            try
            {
                var file = await StubFileService.RunAsync(n.Stub, ct);
                if (!string.IsNullOrWhiteSpace(n.Stub.SaveAs)) RunContext.Set(n.Stub.SaveAs.Trim(), file);
                ok = true; Log("INFO", $"Stub service created {file}" + (string.IsNullOrWhiteSpace(n.Stub.SaveAs) ? "" : $"  (saved as {{var:{n.Stub.SaveAs.Trim()}}})"));
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { Log("FAIL", "Stub service failed: " + ex.Message); }
        }
        else if (n.Cases.Count > 0)
        {
            foreach (var c in n.Cases.ToList())
            {
                ct.ThrowIfCancellationRequested();
                c.Status = "Pending"; c.Message = ""; c.Duration = 0;
                await Runner.RunAsync(c, ct);
                Log(c.Status == "Passed" ? "INFO" : "FAIL", $"Case {c.Id} “{c.Name}” {c.Status.ToLowerInvariant()}: {c.Message}");
            }
            int pass = n.Cases.Count(c => c.Status == "Passed");
            ok = pass == n.Cases.Count;
            Log(ok ? "PASS" : "FAIL", $"{pass}/{n.Cases.Count} test cases passed");
        }
        else if (n.Kind == "TestSuite")
        {
            Log("FAIL", "No Excel test cases imported on this node");
        }
        else
        {
            int attempts = Math.Max(0, n.Retry) + 1;
            for (int i = 1; i <= attempts && !ok; i++)
            {
                var tc = ToTestCase(n);
                await Runner.RunAsync(tc, ct);
                ct.ThrowIfCancellationRequested();
                ok = tc.Status == "Passed";
                Log(ok ? "INFO" : "FAIL", $"Attempt {i}/{attempts}: {tc.Message}");
                if (!ok && i < attempts) await Task.Delay(n.RetryDelayMs, ct);
            }
        }
        n.Status = ok ? "passed" : "failed"; n.LastRun = $"{n.Status} · {DateTime.Now:HH:mm:ss}"; Refresh(n);
        Log(ok ? "PASS" : "FAIL", $"Node “{n.Name}” {(ok ? "completed successfully" : "failed")}");
        return ok;
    }

    // ---------- MQ stub listeners ----------
    readonly List<(FlowNode node, CancellationTokenSource stop, Task<MqStubResult> task)> mqListeners = new();

    /// <summary>RequestCount 0: starts answering in the background and returns. N: waits until N requests are handled.</summary>
    async Task<bool> StartMqAsync(FlowNode n, CancellationToken ct)
    {
        var (queue, options) = await MqStubSetup.OpenAsync(n.Stub);
        var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        async Task<MqStubResult> Listen()
        {
            using (queue)
            {
                var r = await MqStubService.ListenAsync(queue, options, Log, stop.Token);
                Log(r.Ok ? "INFO" : "FAIL", $"Stub (MQ) “{n.Name}” stopped: {r}");
                return r;
            }
        }
        var task = Listen();
        if (options.RequestCount > 0)
        {
            var result = await task;
            ct.ThrowIfCancellationRequested();
            return result.Ok;
        }
        // the first receive shows a wrong queue name or missing authority at once: report that on this node
        if (await Task.WhenAny(task, Task.Delay(3000, ct)) == task) return (await task).Ok;
        mqListeners.Add((n, stop, task));
        Log("INFO", queue is LocalFolderQueue lq
            ? $"Stub (MQ) listening on folder {lq.RequestFolder}, replies go to {lq.ReplyFolder}"
            : "Stub (MQ) listening");
        return true;
    }

    /// <summary>API mock: listens on the configured address. CallCount 0: answers in the background and returns. N: waits until N calls are handled.</summary>
    async Task<bool> StartApiAsync(FlowNode n, CancellationToken ct)
    {
        var (listener, options) = ApiMockService.Open(n.Stub);
        if (!string.IsNullOrWhiteSpace(n.Stub.SaveAs)) RunContext.Set(n.Stub.SaveAs.Trim(), options.Prefix.TrimEnd('/'));
        var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        async Task<MqStubResult> Listen()
        {
            var r = await ApiMockService.ListenAsync(listener, options, Log, stop.Token);
            Log(r.Ok ? "INFO" : "FAIL", $"Stub (API) “{n.Name}” stopped: {r}");
            return r;
        }
        Log("INFO", $"Stub (API) listening on {options.Prefix}" + (string.IsNullOrWhiteSpace(n.Stub.SaveAs) ? "" : $"  (saved as {{var:{n.Stub.SaveAs.Trim()}}}, without the last /)"));
        var task = Listen();
        if (options.RequestCount > 0)
        {
            var result = await task;
            ct.ThrowIfCancellationRequested();
            return result.Ok;
        }
        mqListeners.Add((n, stop, task));       // same list as the MQ stub: ended by Stop / end of run
        return true;
    }

    /// <summary>cancel = stop the listeners now; otherwise wait until Stop is pressed. False when a listener had problems.</summary>
    async Task<bool> StopMqAsync(bool cancel)
    {
        bool ok = true;
        foreach (var l in mqListeners.ToList())
        {
            if (cancel) l.stop.Cancel();
            var r = await l.task;
            if (!r.Ok) { ok = false; l.node.Status = "failed"; if (views.ContainsKey(l.node.Id)) Refresh(l.node); }
            mqListeners.Remove(l);
        }
        return ok;
    }

    List<FlowNode> Order()
    {
        var incoming = doc.Edges.Select(e => e.To).ToHashSet();
        var queue = new Queue<FlowNode>(doc.Nodes.Where(n => !incoming.Contains(n.Id)));
        var res = new List<FlowNode>(); var seen = new HashSet<int>();
        while (queue.Count > 0)
        {
            var n = queue.Dequeue(); if (!seen.Add(n.Id)) continue; res.Add(n);
            foreach (var e in doc.Edges.Where(e => e.From == n.Id)) { var t = doc.Nodes.FirstOrDefault(x => x.Id == e.To); if (t != null) queue.Enqueue(t); }
        }
        res.AddRange(doc.Nodes.Where(n => !seen.Contains(n.Id)));
        return res;
    }

    static bool ShouldRun(FlowNode n, string prev)
    {
        var c = n.RunCondition.ToLowerInvariant();
        if (c.Contains("failed")) return prev == "failed";
        if (c.Contains("passed")) return prev == "passed";
        return true;
    }

    async void RunFlow_Click(object s, RoutedEventArgs e)
    {
        if (doc.Nodes.Count == 0) return;
        cts?.Cancel();      // a listener left from an earlier run must not take this run's requests
        await StopMqAsync(cancel: false);
        cts = new CancellationTokenSource(); StopBtn.IsEnabled = true;
        foreach (var n in doc.Nodes) n.Status = "";
        RunContext.Clear();
        RefreshAll(); Log("INFO", $"Flow started: {doc.Nodes.Count} nodes");
        string prev = "passed";
        try
        {
            foreach (var n in Order())
            {
                if (!ShouldRun(n, prev)) { Log("INFO", $"Skipped “{n.Name}” (run condition)"); continue; }
                bool ok = await ExecNodeAsync(n, cts.Token);
                prev = ok ? "passed" : "failed";
                if (!ok && n.OnFailure == "Stop flow") { Log("FAIL", "Flow stopped"); return; }
            }
            bool mqOk = await StopMqAsync(cancel: true);
            Log(mqOk ? "PASS" : "FAIL", mqOk ? "Flow finished" : "Flow finished, but the MQ stub had problems (see above)");
        }
        catch (OperationCanceledException) { Log("INFO", "Flow stopped by user"); }
        finally { await StopMqAsync(cancel: true); StopBtn.IsEnabled = false; }
    }

    async void RunNode_Click(object s, RoutedEventArgs e)
    {
        if (sel == null) return;
        cts?.Cancel();
        await StopMqAsync(cancel: false);
        cts = new CancellationTokenSource(); StopBtn.IsEnabled = true;
        try
        {
            await ExecNodeAsync(sel, cts.Token);
            if (mqListeners.Count > 0) { Log("INFO", "Stub (MQ) is listening. Press Stop to end."); await StopMqAsync(cancel: false); }
        }
        catch (OperationCanceledException) { Log("INFO", "Stopped by user"); }
        finally { StopBtn.IsEnabled = false; }
    }

    void Stop_Click(object s, RoutedEventArgs e) => cts?.Cancel();
}
