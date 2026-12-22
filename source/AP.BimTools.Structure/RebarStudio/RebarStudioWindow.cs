using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace AP.BimTools.Structure.RebarStudio;

internal sealed class RebarStudioWindow : Window
{
    private readonly RebarStudioOptions _options;
    private readonly RebarStudioMode _focusMode;
    private readonly IReadOnlyList<RebarHostInfo> _hosts;
    private readonly Dictionary<string, TextBox> _boxes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, CheckBox> _checks = new(StringComparer.OrdinalIgnoreCase);
    private readonly Canvas _preview = new() { Background = Brushes.White };
    private readonly TextBlock _previewInfo = new() { Foreground = Brushes.DimGray, TextWrapping = TextWrapping.Wrap };
    private readonly TabControl _workflowTabs = new();

    public RebarStudioOptions Options => _options;
    public bool SaveAsDefaults { get; private set; }

    public RebarStudioWindow(RebarStudioOptions initial, RebarStudioMode focusMode, IReadOnlyList<RebarHostInfo> hosts)
    {
        _options = initial.Clone();
        _focusMode = focusMode;
        _hosts = hosts;
        if (focusMode != RebarStudioMode.Auto) _options.Mode = focusMode;

        Title = $"AP-Rebar - {ModeTitle(PreviewMode)} - {hosts.Count} cấu kiện";
        Width = 1260;
        Height = 790;
        MinWidth = 1080;
        MinHeight = 680;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ResizeMode = ResizeMode.CanResize;
        Topmost = true;
        Background = Brushes.White;
        FontFamily = new FontFamily("Segoe UI");

        var root = new DockPanel { Margin = new Thickness(10) };
        var header = BuildHeader();
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);

        var footer = BuildFooter();
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);

        var body = new System.Windows.Controls.Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(540) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        BuildWorkflowTabs();
        System.Windows.Controls.Grid.SetColumn(_workflowTabs, 0);
        body.Children.Add(_workflowTabs);

        var previewPanel = BuildPreviewPanel();
        System.Windows.Controls.Grid.SetColumn(previewPanel, 2);
        body.Children.Add(previewPanel);
        root.Children.Add(body);
        Content = root;

        Loaded += (_, _) => RefreshPreview();
        _workflowTabs.SelectionChanged += (_, _) => RefreshPreview();
    }

    private RebarStudioMode PreviewMode => _focusMode != RebarStudioMode.Auto ? _focusMode : _options.Mode == RebarStudioMode.Auto ? RebarStudioMode.Beam : _options.Mode;

    private UIElement BuildHeader()
    {
        var border = new Border
        {
            Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(245, 247, 249)),
            BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(215, 220, 225)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10),
            Margin = new Thickness(0, 0, 0, 8)
        };
        var stack = new StackPanel();
        stack.Children.Add(new TextBlock
        {
            Text = $"AP-REBAR  |  {ModeTitle(PreviewMode).ToUpperInvariant()}",
            FontWeight = FontWeights.Bold,
            FontSize = 16,
            Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(35, 55, 75))
        });
        stack.Children.Add(new TextBlock
        {
            Text = "Workflow: chọn cấu kiện -> cấu hình hình học/thép -> xem sơ đồ -> lưu preset -> tạo thép. Cấu kiện hình học không hỗ trợ sẽ được bỏ qua thay vì đoán.",
            Margin = new Thickness(0, 4, 0, 0),
            Foreground = Brushes.DimGray,
            TextWrapping = TextWrapping.Wrap
        });
        border.Child = stack;
        return border;
    }

    private UIElement BuildFooter()
    {
        var panel = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var replace = new CheckBox { Content = "Thay thế thép hiện có của host", IsChecked = _options.ReplaceExisting, Margin = new Thickness(0, 0, 18, 0), VerticalAlignment = VerticalAlignment.Center };
        _checks[nameof(RebarStudioOptions.ReplaceExisting)] = replace;
        replace.Checked += (_, _) => RefreshPreview(); replace.Unchecked += (_, _) => RefreshPreview();
        left.Children.Add(replace);
        left.Children.Add(new TextBlock { Text = "Chỉ bật khi AP-Rebar quản lý toàn bộ thép của cấu kiện.", Foreground = Brushes.DimGray, VerticalAlignment = VerticalAlignment.Center });
        DockPanel.SetDock(left, Dock.Left);
        panel.Children.Add(left);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var save = new Button { Content = "Lưu preset", MinWidth = 110, Height = 34, Margin = new Thickness(6, 0, 0, 0) };
        var apply = new Button { Content = "Tạo thép", MinWidth = 110, Height = 34, Margin = new Thickness(6, 0, 0, 0), IsDefault = true };
        var cancel = new Button { Content = "Đóng", MinWidth = 95, Height = 34, Margin = new Thickness(6, 0, 0, 0), IsCancel = true };
        save.Click += (_, _) =>
        {
            if (!ReadUi()) return;
            SaveAsDefaults = true;
            RebarStudioSettingsStore.Save(_options);
            save.Content = "Đã lưu";
        };
        apply.Click += (_, _) =>
        {
            if (!ReadUi()) return;
            DialogResult = true;
            Close();
        };
        buttons.Children.Add(save); buttons.Children.Add(apply); buttons.Children.Add(cancel);
        DockPanel.SetDock(buttons, Dock.Right);
        panel.Children.Add(buttons);
        return panel;
    }

    private UIElement BuildPreviewPanel()
    {
        var grid = new System.Windows.Controls.Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(145) });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(72) });

        var hostBox = new GroupBox { Header = "Danh sách cấu kiện đã chọn", Margin = new Thickness(0, 0, 0, 8) };
        var list = new ListBox { Margin = new Thickness(6) };
        foreach (var h in _hosts) list.Items.Add(h.Display + (string.IsNullOrWhiteSpace(h.LevelName) ? "" : $"  |  {h.LevelName}"));
        if (list.Items.Count > 0) list.SelectedIndex = 0;
        hostBox.Content = list;
        System.Windows.Controls.Grid.SetRow(hostBox, 0); grid.Children.Add(hostBox);

        var previewBorder = new Border
        {
            BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(205, 210, 215)),
            BorderThickness = new Thickness(1),
            Background = Brushes.White,
            Margin = new Thickness(0, 0, 0, 8),
            Child = _preview
        };
        System.Windows.Controls.Grid.SetRow(previewBorder, 1); grid.Children.Add(previewBorder);

        var infoBorder = new Border
        {
            BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(220, 225, 230)),
            BorderThickness = new Thickness(1),
            Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(249, 250, 251)),
            Padding = new Thickness(8),
            Child = _previewInfo
        };
        System.Windows.Controls.Grid.SetRow(infoBorder, 2); grid.Children.Add(infoBorder);
        return grid;
    }

    private void BuildWorkflowTabs()
    {
        if (_focusMode == RebarStudioMode.Auto)
        {
            _workflowTabs.Items.Add(BuildGeneralTab());
            _workflowTabs.Items.Add(BuildBeamWorkflow());
            _workflowTabs.Items.Add(BuildColumnWorkflow());
            _workflowTabs.Items.Add(BuildWallWorkflow());
            _workflowTabs.Items.Add(BuildSlabWorkflow());
            _workflowTabs.Items.Add(BuildFoundationWorkflow());
            return;
        }

        foreach (var tab in _focusMode switch
        {
            RebarStudioMode.Beam => BeamSections(),
            RebarStudioMode.Column => ColumnSections(),
            RebarStudioMode.Wall => WallSections(),
            RebarStudioMode.Slab => SlabSections(),
            RebarStudioMode.Foundation => FoundationSections(),
            _ => GeneralSections()
        }) _workflowTabs.Items.Add(tab);
    }

    private IEnumerable<TabItem> GeneralSections()
    {
        yield return BuildGeneralTab();
    }

    private TabItem BuildGeneralTab()
    {
        var panel = FormPanel();
        AddSection(panel, "CÀI ĐẶT CHUNG");
        AddDouble(panel, nameof(RebarStudioOptions.CoverMm), "Lớp bảo vệ", _options.CoverMm, "mm");
        AddText(panel, nameof(RebarStudioOptions.MarkPrefix), "Tiền tố Mark", _options.MarkPrefix);
        AddText(panel, nameof(RebarStudioOptions.PresetName), "Tên preset", _options.PresetName);
        AddNote(panel, "Preset được lưu tại AppData của người dùng và dùng lại bằng lệnh Áp dụng preset.");
        return Tab("Cài đặt chung", panel);
    }

    private TabItem BuildBeamWorkflow() => Tab("Dầm", new TextBlock { Text = "Mở menu Thép dầm để dùng workflow dầm chi tiết." });
    private TabItem BuildColumnWorkflow() => Tab("Cột", new TextBlock { Text = "Mở menu Thép cột để dùng workflow cột chi tiết." });
    private TabItem BuildWallWorkflow() => Tab("Tường/Vách", new TextBlock { Text = "Mở menu Thép tường/vách để dùng workflow chi tiết." });
    private TabItem BuildSlabWorkflow() => Tab("Sàn", new TextBlock { Text = "Mở menu Thép sàn để dùng workflow sàn chi tiết." });
    private TabItem BuildFoundationWorkflow() => Tab("Móng", new TextBlock { Text = "Mở menu Thép móng để dùng workflow móng chi tiết." });

    private IEnumerable<TabItem> BeamSections()
    {
        var general = FormPanel();
        AddSection(general, "THÔNG TIN & CÀI ĐẶT");
        AddDouble(general, nameof(RebarStudioOptions.CoverMm), "Lớp bảo vệ", _options.CoverMm, "mm");
        AddDouble(general, nameof(RebarStudioOptions.BeamLayerClearSpacingMm), "Khoảng hở giữa các lớp thép", _options.BeamLayerClearSpacingMm, "mm");
        AddText(general, nameof(RebarStudioOptions.PresetName), "Tên preset", _options.PresetName);
        AddText(general, nameof(RebarStudioOptions.MarkPrefix), "Tiền tố Mark", _options.MarkPrefix);
        AddNote(general, "Kích thước dầm được đọc từ model. AP-Rebar hiện hỗ trợ dầm thẳng, gần nằm ngang, tiết diện regular.");
        yield return Tab("Hình học & bố trí", general);

        var main = FormPanel();
        AddSection(main, "THÉP TRÊN");
        AddLayer(main, "Lớp 1", nameof(RebarStudioOptions.BeamTopCount), _options.BeamTopCount, nameof(RebarStudioOptions.BeamTopDiameterMm), _options.BeamTopDiameterMm);
        AddLayer(main, "Lớp 2", nameof(RebarStudioOptions.BeamTopLayer2Count), _options.BeamTopLayer2Count, nameof(RebarStudioOptions.BeamTopLayer2DiameterMm), _options.BeamTopLayer2DiameterMm);
        AddLayer(main, "Lớp 3", nameof(RebarStudioOptions.BeamTopLayer3Count), _options.BeamTopLayer3Count, nameof(RebarStudioOptions.BeamTopLayer3DiameterMm), _options.BeamTopLayer3DiameterMm);
        AddSection(main, "THÉP DƯỚI");
        AddLayer(main, "Lớp 1", nameof(RebarStudioOptions.BeamBottomCount), _options.BeamBottomCount, nameof(RebarStudioOptions.BeamBottomDiameterMm), _options.BeamBottomDiameterMm);
        AddLayer(main, "Lớp 2", nameof(RebarStudioOptions.BeamBottomLayer2Count), _options.BeamBottomLayer2Count, nameof(RebarStudioOptions.BeamBottomLayer2DiameterMm), _options.BeamBottomLayer2DiameterMm);
        AddLayer(main, "Lớp 3", nameof(RebarStudioOptions.BeamBottomLayer3Count), _options.BeamBottomLayer3Count, nameof(RebarStudioOptions.BeamBottomLayer3DiameterMm), _options.BeamBottomLayer3DiameterMm);
        yield return Tab("Thép chủ", main);

        var add = FormPanel();
        AddSection(add, "THÉP TĂNG CƯỜNG GỐI");
        AddInt(add, nameof(RebarStudioOptions.BeamExtraTopCount), "Thép trên tăng cường - số thanh", _options.BeamExtraTopCount);
        AddDouble(add, nameof(RebarStudioOptions.BeamExtraTopDiameterMm), "Đường kính", _options.BeamExtraTopDiameterMm, "mm");
        AddDouble(add, nameof(RebarStudioOptions.BeamExtraSupportRatio), "Chiều dài / nhịp mỗi đầu", _options.BeamExtraSupportRatio, "0-0.50");
        AddSection(add, "THÉP DƯỚI GIỮA NHỊP");
        AddInt(add, nameof(RebarStudioOptions.BeamExtraBottomCount), "Số thanh", _options.BeamExtraBottomCount);
        AddDouble(add, nameof(RebarStudioOptions.BeamExtraBottomDiameterMm), "Đường kính", _options.BeamExtraBottomDiameterMm, "mm");
        AddDouble(add, nameof(RebarStudioOptions.BeamExtraBottomMidRatio), "Chiều dài / nhịp", _options.BeamExtraBottomMidRatio, "0-0.95");
        AddSection(add, "THÉP CẤU TẠO");
        AddInt(add, nameof(RebarStudioOptions.BeamHangerCount), "Thép giá - số thanh", _options.BeamHangerCount);
        AddDouble(add, nameof(RebarStudioOptions.BeamHangerDiameterMm), "Thép giá - đường kính", _options.BeamHangerDiameterMm, "mm");
        AddDouble(add, nameof(RebarStudioOptions.BeamHangerDepthRatio), "Vị trí từ mép trên / h", _options.BeamHangerDepthRatio, "0-1.00");
        AddInt(add, nameof(RebarStudioOptions.BeamShoulderBarsPerSide), "Thép vai bò - số thanh mỗi bên", _options.BeamShoulderBarsPerSide);
        AddDouble(add, nameof(RebarStudioOptions.BeamShoulderDiameterMm), "Thép vai bò - đường kính", _options.BeamShoulderDiameterMm, "mm");
        AddDouble(add, nameof(RebarStudioOptions.BeamShoulderDepthRatio), "Vị trí vai bò từ mép trên / h", _options.BeamShoulderDepthRatio, "0-1.00");
        AddInt(add, nameof(RebarStudioOptions.BeamSideBarsPerSide), "Thép hông - số thanh mỗi bên", _options.BeamSideBarsPerSide);
        AddDouble(add, nameof(RebarStudioOptions.BeamSideBarDiameterMm), "Thép hông - đường kính", _options.BeamSideBarDiameterMm, "mm");
        yield return Tab("Gia cường & cấu tạo", add);

        var stirrup = FormPanel();
        AddSection(stirrup, "PHÂN VÙNG ĐAI");
        AddDouble(stirrup, nameof(RebarStudioOptions.BeamStirrupDiameterMm), "Đường kính đai", _options.BeamStirrupDiameterMm, "mm");
        AddDouble(stirrup, nameof(RebarStudioOptions.BeamStirrupStartOffsetMm), "Đai đầu cách mép", _options.BeamStirrupStartOffsetMm, "mm");
        AddDouble(stirrup, nameof(RebarStudioOptions.BeamSupportZoneRatio), "Chiều dài vùng gối / nhịp", _options.BeamSupportZoneRatio, "0-0.45");
        AddDouble(stirrup, nameof(RebarStudioOptions.BeamSupportSpacingMm), "A1 - khoảng cách vùng gối", _options.BeamSupportSpacingMm, "mm");
        AddDouble(stirrup, nameof(RebarStudioOptions.BeamMidSpacingMm), "A2 - khoảng cách giữa nhịp", _options.BeamMidSpacingMm, "mm");
        AddNote(stirrup, "Ba vùng đai trái / giữa / phải được tạo bằng shape-driven Rebar Set với Maximum Spacing.");
        yield return Tab("Thép đai", stirrup);

        var data = FormPanel();
        AddSection(data, "GÁN THÔNG TIN & TRIỂN KHAI");
        AddText(data, nameof(RebarStudioOptions.MarkPrefix), "Tiền tố Mark", _options.MarkPrefix);
        AddText(data, nameof(RebarStudioOptions.PresetName), "Tên cấu hình", _options.PresetName);
        AddNote(data, "Sau khi tạo thép, dùng menu Thép dầm -> Tạo mặt cắt thép dầm / Kiểm tra dầm 3D / Xuất BBS thép dầm.");
        yield return Tab("Gán thông tin", data);
    }

    private IEnumerable<TabItem> ColumnSections()
    {
        var general = FormPanel();
        AddSection(general, "CÀI ĐẶT CHUNG");
        AddDouble(general, nameof(RebarStudioOptions.CoverMm), "Lớp bảo vệ", _options.CoverMm, "mm");
        AddText(general, nameof(RebarStudioOptions.PresetName), "Tên preset", _options.PresetName);
        AddText(general, nameof(RebarStudioOptions.MarkPrefix), "Tiền tố Mark", _options.MarkPrefix);
        AddNote(general, "Hình học cột và chiều cao tầng được đọc từ model. Cột nghiêng hoặc tiết diện bất thường sẽ bị bỏ qua.");
        yield return Tab("Hình học & bố trí thép", general);

        var main = FormPanel();
        AddSection(main, "THÉP CHỦ");
        AddInt(main, nameof(RebarStudioOptions.ColumnBarsX), "Số thanh theo cạnh X (kể góc)", _options.ColumnBarsX);
        AddInt(main, nameof(RebarStudioOptions.ColumnBarsY), "Số thanh theo cạnh Y (kể góc)", _options.ColumnBarsY);
        AddDouble(main, nameof(RebarStudioOptions.ColumnMainDiameterMm), "Đường kính thép chủ", _options.ColumnMainDiameterMm, "mm");
        AddSection(main, "NỐI / NEO - QUY TẮC PRESET");
        AddDouble(main, nameof(RebarStudioOptions.ColumnLapMultiplier), "Chiều dài nối chồng", _options.ColumnLapMultiplier, "xD");
        AddDouble(main, nameof(RebarStudioOptions.ColumnSpliceStaggerMultiplier), "Khoảng cách hai lần nối", _options.ColumnSpliceStaggerMultiplier, "xD");
        AddDouble(main, nameof(RebarStudioOptions.ColumnTopAnchorMm), "Neo đỉnh", _options.ColumnTopAnchorMm, "mm");
        AddNote(main, "Các thông số nối/neo hiện được lưu trong preset để phục vụ bước engine nối thép nâng cao; thép chủ hiện tạo liên tục trong host.");
        yield return Tab("Thép chủ", main);

        var ties = FormPanel();
        AddSection(ties, "THÉP ĐAI");
        AddDouble(ties, nameof(RebarStudioOptions.ColumnTieDiameterMm), "Đường kính đai", _options.ColumnTieDiameterMm, "mm");
        AddDouble(ties, nameof(RebarStudioOptions.ColumnEndZoneRatio), "Chiều cao vùng đai dày / H", _options.ColumnEndZoneRatio, "0-0.45");
        AddDouble(ties, nameof(RebarStudioOptions.ColumnEndZoneMinMm), "Chiều cao vùng đai dày tối thiểu", _options.ColumnEndZoneMinMm, "mm");
        AddDouble(ties, nameof(RebarStudioOptions.ColumnEndSpacingMm), "A1 - khoảng cách vùng đầu", _options.ColumnEndSpacingMm, "mm");
        AddDouble(ties, nameof(RebarStudioOptions.ColumnMidSpacingMm), "A2 - khoảng cách giữa cột", _options.ColumnMidSpacingMm, "mm");
        yield return Tab("Thép đai", ties);

        var starter = FormPanel();
        AddSection(starter, "THÉP CHỜ MÓNG");
        AddDouble(starter, nameof(RebarStudioOptions.ColumnStarterDiameterMm), "Đường kính thép chờ", _options.ColumnStarterDiameterMm, "mm");
        AddDouble(starter, nameof(RebarStudioOptions.ColumnStarterEmbedMm), "Chiều sâu neo vào móng", _options.ColumnStarterEmbedMm, "mm");
        AddDouble(starter, nameof(RebarStudioOptions.ColumnStarterProjectionMm), "Chiều cao thép chờ", _options.ColumnStarterProjectionMm, "mm");
        AddNote(starter, "Lệnh Thép chờ cột -> móng tự tìm móng gần nhất nằm dưới tâm cột.");
        yield return Tab("Thép móng", starter);

        var data = FormPanel();
        AddSection(data, "GÁN THÔNG TIN");
        AddText(data, nameof(RebarStudioOptions.MarkPrefix), "Tiền tố Mark", _options.MarkPrefix);
        AddText(data, nameof(RebarStudioOptions.PresetName), "Tên cấu hình", _options.PresetName);
        AddNote(data, "Dùng Bản vẽ & BBS để tạo section, 3D review, schedule và BBS sau khi bố trí.");
        yield return Tab("Cài đặt chung", data);
    }

    private IEnumerable<TabItem> WallSections()
    {
        var general = FormPanel();
        AddSection(general, "CÀI ĐẶT CHUNG");
        AddDouble(general, nameof(RebarStudioOptions.CoverMm), "Lớp bảo vệ", _options.CoverMm, "mm");
        AddCheck(general, nameof(RebarStudioOptions.WallBothFaces), "Bố trí hai mặt", _options.WallBothFaces);
        AddText(general, nameof(RebarStudioOptions.PresetName), "Tên preset", _options.PresetName);
        yield return Tab("Cài đặt chung", general);

        var vert = FormPanel();
        AddSection(vert, "THÉP ĐỨNG");
        AddDouble(vert, nameof(RebarStudioOptions.WallVerticalDiameterMm), "Đường kính", _options.WallVerticalDiameterMm, "mm");
        AddDouble(vert, nameof(RebarStudioOptions.WallVerticalSpacingMm), "Khoảng cách", _options.WallVerticalSpacingMm, "mm");
        AddDouble(vert, nameof(RebarStudioOptions.WallStarterEmbedMm), "Neo/chờ xuống móng - preset", _options.WallStarterEmbedMm, "mm");
        AddDouble(vert, nameof(RebarStudioOptions.WallTopAnchorMm), "Neo đỉnh - preset", _options.WallTopAnchorMm, "mm");
        yield return Tab("Thép đứng", vert);

        var hor = FormPanel();
        AddSection(hor, "THÉP NGANG");
        AddDouble(hor, nameof(RebarStudioOptions.WallHorizontalDiameterMm), "Đường kính", _options.WallHorizontalDiameterMm, "mm");
        AddDouble(hor, nameof(RebarStudioOptions.WallHorizontalSpacingMm), "Khoảng cách", _options.WallHorizontalSpacingMm, "mm");
        AddDouble(hor, nameof(RebarStudioOptions.WallLapMultiplier), "Nối chồng - quy tắc preset", _options.WallLapMultiplier, "xD");
        yield return Tab("Thép ngang", hor);

        var boundary = FormPanel();
        AddSection(boundary, "THÉP BIÊN / GIA CƯỜNG");
        AddInt(boundary, nameof(RebarStudioOptions.WallBoundaryBars), "Số thanh biên mỗi đầu / mỗi mặt", _options.WallBoundaryBars);
        AddDouble(boundary, nameof(RebarStudioOptions.WallBoundaryDiameterMm), "Đường kính thép biên", _options.WallBoundaryDiameterMm, "mm");
        AddNote(boundary, "Thép biên được đặt tại hai đầu vách. Gia cường quanh lỗ mở sẽ được tách thành engine riêng để không tạo sai hình học.");
        yield return Tab("Biên & gia cường", boundary);

        var data = FormPanel();
        AddSection(data, "GÁN THÔNG TIN");
        AddText(data, nameof(RebarStudioOptions.MarkPrefix), "Tiền tố Mark", _options.MarkPrefix);
        AddText(data, nameof(RebarStudioOptions.PresetName), "Tên cấu hình", _options.PresetName);
        yield return Tab("Gán thông tin", data);
    }

    private IEnumerable<TabItem> SlabSections()
    {
        var general = FormPanel();
        AddSection(general, "CÀI ĐẶT SÀN");
        AddDouble(general, nameof(RebarStudioOptions.CoverMm), "Lớp bảo vệ", _options.CoverMm, "mm");
        AddText(general, nameof(RebarStudioOptions.PresetName), "Tên preset", _options.PresetName);
        AddNote(general, "AP-Rebar tạo mat theo hệ X/Y của model từ extents của sàn nằm ngang.");
        yield return Tab("Cài đặt sàn", general);

        var bottom = FormPanel();
        AddSection(bottom, "THÉP LỚP DƯỚI");
        AddDouble(bottom, nameof(RebarStudioOptions.SlabBottomXDiameterMm), "X - đường kính", _options.SlabBottomXDiameterMm, "mm");
        AddDouble(bottom, nameof(RebarStudioOptions.SlabBottomXSpacingMm), "X - khoảng cách", _options.SlabBottomXSpacingMm, "mm");
        AddDouble(bottom, nameof(RebarStudioOptions.SlabBottomYDiameterMm), "Y - đường kính", _options.SlabBottomYDiameterMm, "mm");
        AddDouble(bottom, nameof(RebarStudioOptions.SlabBottomYSpacingMm), "Y - khoảng cách", _options.SlabBottomYSpacingMm, "mm");
        yield return Tab("Thép lớp dưới", bottom);

        var top = FormPanel();
        AddSection(top, "THÉP LỚP TRÊN");
        AddCheck(top, nameof(RebarStudioOptions.SlabCreateTop), "Tạo lớp trên", _options.SlabCreateTop);
        AddDouble(top, nameof(RebarStudioOptions.SlabTopXDiameterMm), "X - đường kính", _options.SlabTopXDiameterMm, "mm");
        AddDouble(top, nameof(RebarStudioOptions.SlabTopXSpacingMm), "X - khoảng cách", _options.SlabTopXSpacingMm, "mm");
        AddDouble(top, nameof(RebarStudioOptions.SlabTopYDiameterMm), "Y - đường kính", _options.SlabTopYDiameterMm, "mm");
        AddDouble(top, nameof(RebarStudioOptions.SlabTopYSpacingMm), "Y - khoảng cách", _options.SlabTopYSpacingMm, "mm");
        yield return Tab("Thép lớp trên", top);

        var extra = FormPanel();
        AddSection(extra, "THÉP MŨ / GIA CƯỜNG - QUY TẮC PRESET");
        AddCheck(extra, nameof(RebarStudioOptions.SlabCreateSupportTop), "Kích hoạt thép mũ/gia cường", _options.SlabCreateSupportTop);
        AddDouble(extra, nameof(RebarStudioOptions.SlabSupportTopDiameterMm), "Đường kính", _options.SlabSupportTopDiameterMm, "mm");
        AddDouble(extra, nameof(RebarStudioOptions.SlabSupportTopSpacingMm), "Khoảng cách", _options.SlabSupportTopSpacingMm, "mm");
        AddDouble(extra, nameof(RebarStudioOptions.SlabSupportBandRatio), "Bề rộng dải / nhịp", _options.SlabSupportBandRatio, "0-0.50");
        AddNote(extra, "Bản v2.3 lưu quy tắc thép mũ theo preset; engine nhận diện gối/ô sàn tự động sẽ được tách riêng để không suy đoán cạnh gối.");
        yield return Tab("Thép mũ / gia cường", extra);

        var construct = FormPanel();
        AddSection(construct, "CẤU TẠO / LỖ MỞ");
        AddCheck(construct, nameof(RebarStudioOptions.SlabOpeningEdgeRebar), "Gia cường mép lỗ mở - lưu preset", _options.SlabOpeningEdgeRebar);
        AddText(construct, nameof(RebarStudioOptions.MarkPrefix), "Tiền tố Mark", _options.MarkPrefix);
        AddNote(construct, "Không tự tạo thép mép lỗ khi chưa xác định được opening loop và phương chịu lực; tránh tạo sai trên sàn dự án thật.");
        yield return Tab("Cấu tạo & lỗ mở", construct);
    }

    private IEnumerable<TabItem> FoundationSections()
    {
        var general = FormPanel();
        AddSection(general, "CÀI ĐẶT CHUNG");
        AddDouble(general, nameof(RebarStudioOptions.CoverMm), "Lớp bảo vệ", _options.CoverMm, "mm");
        AddText(general, nameof(RebarStudioOptions.PresetName), "Tên preset", _options.PresetName);
        AddText(general, nameof(RebarStudioOptions.MarkPrefix), "Tiền tố Mark", _options.MarkPrefix);
        AddNote(general, "Hình học móng được đọc từ FamilyInstance. AP-Rebar hiện ưu tiên móng regular, trục Z đứng.");
        yield return Tab("Cài đặt chung", general);

        var bottom = FormPanel();
        AddSection(bottom, "THÉP LỚP DƯỚI");
        AddDouble(bottom, nameof(RebarStudioOptions.FoundationBottomXDiameterMm), "X - đường kính", _options.FoundationBottomXDiameterMm, "mm");
        AddDouble(bottom, nameof(RebarStudioOptions.FoundationBottomXSpacingMm), "X - khoảng cách", _options.FoundationBottomXSpacingMm, "mm");
        AddDouble(bottom, nameof(RebarStudioOptions.FoundationBottomYDiameterMm), "Y - đường kính", _options.FoundationBottomYDiameterMm, "mm");
        AddDouble(bottom, nameof(RebarStudioOptions.FoundationBottomYSpacingMm), "Y - khoảng cách", _options.FoundationBottomYSpacingMm, "mm");
        yield return Tab("Thép lớp dưới", bottom);

        var top = FormPanel();
        AddSection(top, "THÉP LỚP TRÊN");
        AddCheck(top, nameof(RebarStudioOptions.FoundationCreateTop), "Tạo lớp trên", _options.FoundationCreateTop);
        AddDouble(top, nameof(RebarStudioOptions.FoundationTopXDiameterMm), "X - đường kính", _options.FoundationTopXDiameterMm, "mm");
        AddDouble(top, nameof(RebarStudioOptions.FoundationTopXSpacingMm), "X - khoảng cách", _options.FoundationTopXSpacingMm, "mm");
        AddDouble(top, nameof(RebarStudioOptions.FoundationTopYDiameterMm), "Y - đường kính", _options.FoundationTopYDiameterMm, "mm");
        AddDouble(top, nameof(RebarStudioOptions.FoundationTopYSpacingMm), "Y - khoảng cách", _options.FoundationTopYSpacingMm, "mm");
        yield return Tab("Thép lớp trên", top);

        var side = FormPanel();
        AddSection(side, "THÉP THÀNH / CẤU TẠO - QUY TẮC PRESET");
        AddCheck(side, nameof(RebarStudioOptions.FoundationCreateSideBars), "Tạo thép thành khi engine hỗ trợ", _options.FoundationCreateSideBars);
        AddDouble(side, nameof(RebarStudioOptions.FoundationSideDiameterMm), "Thép thành - đường kính", _options.FoundationSideDiameterMm, "mm");
        AddDouble(side, nameof(RebarStudioOptions.FoundationSideSpacingMm), "Thép thành - khoảng cách", _options.FoundationSideSpacingMm, "mm");
        AddCheck(side, nameof(RebarStudioOptions.FoundationCreateConstructionBars), "Thép cấu tạo", _options.FoundationCreateConstructionBars);
        AddDouble(side, nameof(RebarStudioOptions.FoundationConstructionDiameterMm), "Cấu tạo - đường kính", _options.FoundationConstructionDiameterMm, "mm");
        AddDouble(side, nameof(RebarStudioOptions.FoundationConstructionSpacingMm), "Cấu tạo - khoảng cách", _options.FoundationConstructionSpacingMm, "mm");
        AddNote(side, "Lớp trên/dưới được tạo thật. Thép thành/cấu tạo được lưu trong preset để triển khai theo từng loại móng ở engine tiếp theo.");
        yield return Tab("Thành móng & cấu tạo", side);

        var starter = FormPanel();
        AddSection(starter, "THÉP CHỜ CỘT");
        AddDouble(starter, nameof(RebarStudioOptions.ColumnStarterDiameterMm), "Đường kính thép chờ", _options.ColumnStarterDiameterMm, "mm");
        AddDouble(starter, nameof(RebarStudioOptions.ColumnStarterEmbedMm), "Neo vào móng", _options.ColumnStarterEmbedMm, "mm");
        AddDouble(starter, nameof(RebarStudioOptions.ColumnStarterProjectionMm), "Nhô lên khỏi móng", _options.ColumnStarterProjectionMm, "mm");
        AddNote(starter, "Dùng menu Thép móng -> Tạo thép chờ cột sau khi chọn cột phía trên móng.");
        yield return Tab("Thép chờ", starter);
    }

    private static StackPanel FormPanel() => new() { Margin = new Thickness(12) };

    private static TabItem Tab(string header, UIElement child)
    {
        var scroll = child is ScrollViewer ? child : new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = child };
        return new TabItem { Header = header, Content = scroll };
    }

    private void AddSection(System.Windows.Controls.Panel panel, string title) => panel.Children.Add(new TextBlock
    {
        Text = title,
        FontWeight = FontWeights.Bold,
        Margin = new Thickness(0, 12, 0, 5),
        Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(45, 75, 105))
    });

    private static void AddNote(System.Windows.Controls.Panel panel, string text) => panel.Children.Add(new Border
    {
        Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(246, 249, 252)),
        BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(215, 225, 235)),
        BorderThickness = new Thickness(1),
        Padding = new Thickness(8),
        Margin = new Thickness(0, 8, 0, 8),
        Child = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Foreground = Brushes.DimGray }
    });

    private void AddLayer(System.Windows.Controls.Panel panel, string label, string countKey, int count, string diaKey, double dia)
    {
        var group = new System.Windows.Controls.Grid { Margin = new Thickness(0, 3, 0, 3) };
        group.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
        group.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(70) });
        group.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(42) });
        group.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(80) });
        group.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(38) });
        var t = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center };
        var countBox = MakeBox(countKey, count.ToString(CultureInfo.InvariantCulture), 58);
        var x = new TextBlock { Text = "thanh", Margin = new Thickness(5, 5, 5, 0), Foreground = Brushes.DimGray };
        var diaBox = MakeBox(diaKey, dia.ToString("0.###", CultureInfo.InvariantCulture), 68);
        var mm = new TextBlock { Text = "mm", Margin = new Thickness(5, 5, 0, 0), Foreground = Brushes.DimGray };
        System.Windows.Controls.Grid.SetColumn(t, 0); System.Windows.Controls.Grid.SetColumn(countBox, 1); System.Windows.Controls.Grid.SetColumn(x, 2); System.Windows.Controls.Grid.SetColumn(diaBox, 3); System.Windows.Controls.Grid.SetColumn(mm, 4);
        group.Children.Add(t); group.Children.Add(countBox); group.Children.Add(x); group.Children.Add(diaBox); group.Children.Add(mm);
        panel.Children.Add(group);
    }

    private void AddText(System.Windows.Controls.Panel panel, string key, string label, string value)
    {
        var row = Row(label, out var valuePanel);
        var box = MakeBox(key, value, 210);
        valuePanel.Children.Add(box);
        panel.Children.Add(row);
    }

    private void AddDouble(System.Windows.Controls.Panel panel, string key, string label, double value, string suffix)
    {
        var row = Row(label, out var valuePanel);
        var box = MakeBox(key, value.ToString("0.###", CultureInfo.InvariantCulture), 100);
        valuePanel.Children.Add(box);
        valuePanel.Children.Add(new TextBlock { Text = suffix, Margin = new Thickness(8, 5, 0, 0), Foreground = Brushes.DimGray });
        panel.Children.Add(row);
    }

    private void AddInt(System.Windows.Controls.Panel panel, string key, string label, int value)
    {
        var row = Row(label, out var valuePanel);
        var box = MakeBox(key, value.ToString(CultureInfo.InvariantCulture), 100);
        valuePanel.Children.Add(box);
        panel.Children.Add(row);
    }

    private TextBox MakeBox(string key, string text, double width)
    {
        var box = new TextBox { Text = text, Width = width, Height = 26, VerticalContentAlignment = VerticalAlignment.Center };
        _boxes[key] = box;
        box.TextChanged += (_, _) => RefreshPreview(false);
        return box;
    }

    private void AddCheck(System.Windows.Controls.Panel panel, string key, string label, bool value)
    {
        var check = new CheckBox { Content = label, IsChecked = value, Margin = new Thickness(0, 7, 0, 7) };
        _checks[key] = check;
        check.Checked += (_, _) => RefreshPreview(false);
        check.Unchecked += (_, _) => RefreshPreview(false);
        panel.Children.Add(check);
    }

    private static System.Windows.Controls.Grid Row(string label, out StackPanel valuePanel)
    {
        var grid = new System.Windows.Controls.Grid { Margin = new Thickness(0, 4, 0, 4) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(285) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var text = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
        valuePanel = new StackPanel { Orientation = Orientation.Horizontal };
        System.Windows.Controls.Grid.SetColumn(valuePanel, 1);
        grid.Children.Add(text); grid.Children.Add(valuePanel);
        return grid;
    }

    private bool ReadUi()
    {
        try
        {
            UpdateOptionsFromUi(false);
            Validate();
            return true;
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Giá trị không hợp lệ: {ex.Message}\nKiểm tra số lượng, đường kính, khoảng cách và tỷ lệ.", "AP-Rebar", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
    }

    private void UpdateOptionsFromUi(bool silent)
    {
        foreach (var kv in _boxes)
        {
            var property = typeof(RebarStudioOptions).GetProperty(kv.Key);
            if (property is null) continue;
            var raw = kv.Value.Text.Trim().Replace(',', '.');
            object? value = null;
            if (property.PropertyType == typeof(string)) value = raw;
            else if (property.PropertyType == typeof(int))
            {
                if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i)) value = i;
                else if (!silent) throw new FormatException(kv.Key);
            }
            else if (property.PropertyType == typeof(double))
            {
                if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) value = d;
                else if (!silent) throw new FormatException(kv.Key);
            }
            if (value is not null) property.SetValue(_options, value);
        }
        foreach (var kv in _checks)
        {
            var property = typeof(RebarStudioOptions).GetProperty(kv.Key);
            property?.SetValue(_options, kv.Value.IsChecked == true);
        }
    }

    private void Validate()
    {
        if (_options.CoverMm <= 0) throw new InvalidOperationException("Lớp bảo vệ phải > 0.");
        var counts = new[]
        {
            _options.BeamTopCount, _options.BeamTopLayer2Count, _options.BeamTopLayer3Count,
            _options.BeamBottomCount, _options.BeamBottomLayer2Count, _options.BeamBottomLayer3Count,
            _options.BeamExtraTopCount, _options.BeamExtraBottomCount, _options.BeamHangerCount, _options.BeamShoulderBarsPerSide, _options.BeamSideBarsPerSide,
            _options.ColumnBarsX, _options.ColumnBarsY, _options.WallBoundaryBars
        };
        if (counts.Any(x => x < 0)) throw new InvalidOperationException("Số lượng thanh không được âm.");
        var layers = new[] { _options.BeamTopCount, _options.BeamTopLayer2Count, _options.BeamTopLayer3Count, _options.BeamBottomCount, _options.BeamBottomLayer2Count, _options.BeamBottomLayer3Count };
        if (layers.Any(x => x == 1)) throw new InvalidOperationException("Mỗi lớp thép dầm phải là 0 hoặc từ 2 thanh.");
        if (_options.ColumnBarsX < 2 || _options.ColumnBarsY < 2) throw new InvalidOperationException("Số thanh cột theo X/Y phải từ 2.");
        if (_options.BeamSupportZoneRatio < 0 || _options.BeamSupportZoneRatio >= 0.5) throw new InvalidOperationException("Tỷ lệ vùng gối dầm phải trong 0-0.45.");
        if (_options.BeamExtraSupportRatio < 0 || _options.BeamExtraSupportRatio > 0.5) throw new InvalidOperationException("Tỷ lệ thép tăng cường gối phải trong 0-0.50.");
        if (_options.BeamExtraBottomMidRatio < 0 || _options.BeamExtraBottomMidRatio > 0.95) throw new InvalidOperationException("Tỷ lệ thép giữa nhịp phải trong 0-0.95.");
        if (_options.ColumnEndZoneRatio < 0 || _options.ColumnEndZoneRatio >= 0.5) throw new InvalidOperationException("Tỷ lệ vùng đai cột phải trong 0-0.45.");
        if (_options.BeamHangerDepthRatio < 0 || _options.BeamHangerDepthRatio > 1 || _options.BeamShoulderDepthRatio < 0 || _options.BeamShoulderDepthRatio > 1)
            throw new InvalidOperationException("Vị trí theo chiều cao phải trong 0-1.");
    }

    private void RefreshPreview(bool updateValues = true)
    {
        if (updateValues)
        {
            try { UpdateOptionsFromUi(true); } catch { }
        }
        if (_preview.ActualWidth < 20 || _preview.ActualHeight < 20) return;
        _preview.Children.Clear();
        var w = _preview.ActualWidth;
        var h = _preview.ActualHeight;
        DrawTitle(12, 8, $"Sơ đồ {ModeTitle(PreviewMode)} - preview cấu hình", 14, true);
        switch (PreviewMode)
        {
            case RebarStudioMode.Beam: DrawBeamPreview(w, h); break;
            case RebarStudioMode.Column: DrawColumnPreview(w, h); break;
            case RebarStudioMode.Wall: DrawWallPreview(w, h); break;
            case RebarStudioMode.Slab: DrawSlabPreview(w, h); break;
            case RebarStudioMode.Foundation: DrawFoundationPreview(w, h); break;
        }
        var host = _hosts.FirstOrDefault();
        _previewInfo.Text = host is null
            ? "Không có dữ liệu cấu kiện."
            : $"Host mẫu: {host.Display}\nPreset: {_options.PresetName} | Cover: {_options.CoverMm:0} mm | Replace existing: {_options.ReplaceExisting}";
    }

    private void DrawBeamPreview(double w, double h)
    {
        var red = Brushes.Crimson; var blue = Brushes.RoyalBlue; var green = Brushes.SeaGreen; var gray = Brushes.DimGray;
        var sx = 55.0; var sy = 65.0; var sw = Math.Min(230, w * .38); var sh = Math.Min(260, h * .62);
        AddRect(sx, sy, sw, sh, Brushes.Transparent, gray, 2);
        AddRect(sx + 14, sy + 14, sw - 28, sh - 28, Brushes.Transparent, green, 1.5);
        DrawLayerDots(sx + 22, sx + sw - 22, sy + 24, _options.BeamTopCount, red);
        DrawLayerDots(sx + 24, sx + sw - 24, sy + 48, _options.BeamTopLayer2Count, red);
        DrawLayerDots(sx + 26, sx + sw - 26, sy + 72, _options.BeamTopLayer3Count, red);
        DrawLayerDots(sx + 22, sx + sw - 22, sy + sh - 24, _options.BeamBottomCount, blue);
        DrawLayerDots(sx + 24, sx + sw - 24, sy + sh - 48, _options.BeamBottomLayer2Count, blue);
        DrawLayerDots(sx + 26, sx + sw - 26, sy + sh - 72, _options.BeamBottomLayer3Count, blue);
        for (var i = 0; i < _options.BeamSideBarsPerSide; i++)
        {
            var yy = sy + 80 + (i + 1) * Math.Max(18, (sh - 160) / Math.Max(1, _options.BeamSideBarsPerSide + 1));
            AddDot(sx + 22, yy, 7, Brushes.DarkOrange); AddDot(sx + sw - 22, yy, 7, Brushes.DarkOrange);
        }
        DrawTitle(sx, sy + sh + 8, "Mặt cắt dầm", 12, false);

        var lx = sx + sw + 65; var ly = sy + 25; var lw = Math.Max(260, w - lx - 35); var lh = 165.0;
        AddRect(lx, ly, lw, lh, new SolidColorBrush(System.Windows.Media.Color.FromRgb(245, 245, 245)), gray, 1.5);
        AddLine(lx + 8, ly + 22, lx + lw - 8, ly + 22, red, 2);
        AddLine(lx + 8, ly + lh - 22, lx + lw - 8, ly + lh - 22, blue, 2);
        if (_options.BeamExtraTopCount > 0)
        {
            var z = Math.Max(.05, Math.Min(.48, _options.BeamExtraSupportRatio));
            AddLine(lx + 8, ly + 38, lx + lw * z, ly + 38, Brushes.OrangeRed, 3);
            AddLine(lx + lw * (1 - z), ly + 38, lx + lw - 8, ly + 38, Brushes.OrangeRed, 3);
        }
        if (_options.BeamExtraBottomCount > 0)
        {
            var z = Math.Max(.05, Math.Min(.95, _options.BeamExtraBottomMidRatio));
            var x0 = lx + lw * (1 - z) * .5; var x1 = lx + lw - lw * (1 - z) * .5;
            AddLine(x0, ly + lh - 38, x1, ly + lh - 38, Brushes.DeepSkyBlue, 3);
        }
        var supportZone = Math.Max(.05, Math.Min(.45, _options.BeamSupportZoneRatio));
        for (var i = 0; i <= 24; i++)
        {
            var t = i / 24.0;
            var dense = t < supportZone || t > 1 - supportZone;
            if ((dense && i % 1 == 0) || (!dense && i % 2 == 0)) AddLine(lx + lw * t, ly + 8, lx + lw * t, ly + lh - 8, green, 1);
        }
        DrawTitle(lx, ly + lh + 8, $"Mặt dọc | Đai gối a{_options.BeamSupportSpacingMm:0} - giữa a{_options.BeamMidSpacingMm:0}", 12, false);
    }

    private void DrawColumnPreview(double w, double h)
    {
        var sx = 55.0; var sy = 70.0; var sw = Math.Min(250, w * .40); var sh = 230.0;
        AddRect(sx, sy, sw, sh, new SolidColorBrush(System.Windows.Media.Color.FromRgb(245,245,245)), Brushes.DimGray, 2);
        AddRect(sx + 18, sy + 18, sw - 36, sh - 36, Brushes.Transparent, Brushes.SeaGreen, 2);
        var bx = Math.Max(2, _options.ColumnBarsX); var by = Math.Max(2, _options.ColumnBarsY);
        for (var i = 0; i < bx; i++) { var x = sx + 25 + (sw - 50) * i / Math.Max(1, bx - 1); AddDot(x, sy + 25, 8, Brushes.Crimson); AddDot(x, sy + sh - 25, 8, Brushes.Crimson); }
        for (var i = 1; i < by - 1; i++) { var y = sy + 25 + (sh - 50) * i / Math.Max(1, by - 1); AddDot(sx + 25, y, 8, Brushes.Crimson); AddDot(sx + sw - 25, y, 8, Brushes.Crimson); }
        DrawTitle(sx, sy + sh + 8, "Mặt cắt cột", 12, false);

        var ex = sx + sw + 80; var ey = sy; var ew = Math.Max(200, w - ex - 50); var eh = Math.Min(360, h - sy - 80);
        AddRect(ex + ew*.35, ey, ew*.30, eh, new SolidColorBrush(System.Windows.Media.Color.FromRgb(245,245,245)), Brushes.DimGray, 2);
        AddLine(ex + ew*.42, ey + 8, ex + ew*.42, ey + eh - 8, Brushes.Crimson, 2);
        AddLine(ex + ew*.58, ey + 8, ex + ew*.58, ey + eh - 8, Brushes.Crimson, 2);
        var endRatio = Math.Max(.08, Math.Min(.45, _options.ColumnEndZoneRatio));
        for (var i = 0; i <= 28; i++)
        {
            var t = i / 28.0; var dense = t < endRatio || t > 1-endRatio;
            if ((dense && i%1==0) || (!dense && i%2==0)) AddLine(ex+ew*.36, ey+eh*t, ex+ew*.64, ey+eh*t, Brushes.RoyalBlue, 1.2);
        }
        DrawTitle(ex, ey + eh + 8, $"Mặt đứng | A1={_options.ColumnEndSpacingMm:0}  A2={_options.ColumnMidSpacingMm:0}", 12, false);
    }

    private void DrawWallPreview(double w, double h)
    {
        var x = 45.0; var y = 65.0; var ww = Math.Max(350, w - 90); var hh = Math.Min(330, h - 120);
        AddRect(x, y, ww, hh, new SolidColorBrush(System.Windows.Media.Color.FromRgb(245,245,245)), Brushes.DimGray, 2);
        for (var i=1;i<16;i++) AddLine(x+ww*i/16,y+8,x+ww*i/16,y+hh-8,Brushes.Crimson,1.2);
        for (var i=1;i<10;i++) AddLine(x+8,y+hh*i/10,x+ww-8,y+hh*i/10,Brushes.RoyalBlue,1.2);
        if (_options.WallBothFaces)
        {
            AddLine(x+12,y+8,x+12,y+hh-8,Brushes.OrangeRed,3); AddLine(x+ww-12,y+8,x+ww-12,y+hh-8,Brushes.OrangeRed,3);
        }
        DrawTitle(x, y + hh + 10, $"Vách: đứng D{_options.WallVerticalDiameterMm:0}@{_options.WallVerticalSpacingMm:0} | ngang D{_options.WallHorizontalDiameterMm:0}@{_options.WallHorizontalSpacingMm:0}", 12, false);
    }

    private void DrawSlabPreview(double w, double h)
    {
        var x=55.0; var y=65.0; var ww=Math.Max(330,w-110); var hh=Math.Min(360,h-120);
        AddRect(x,y,ww,hh,new SolidColorBrush(System.Windows.Media.Color.FromRgb(248,248,248)),Brushes.DimGray,2);
        for(var i=1;i<14;i++) AddLine(x+ww*i/14,y+8,x+ww*i/14,y+hh-8,Brushes.MediumPurple,1);
        for(var i=1;i<10;i++) AddLine(x+8,y+hh*i/10,x+ww-8,y+hh*i/10,Brushes.MediumPurple,1);
        if(_options.SlabCreateTop){ AddRect(x+15,y+15,ww-30,hh-30,Brushes.Transparent,Brushes.OrangeRed,2); }
        if(_options.SlabCreateSupportTop){ AddRect(x+ww*.2,y+15,ww*.6,hh*.18,new SolidColorBrush(System.Windows.Media.Color.FromArgb(60,255,140,0)),Brushes.DarkOrange,1.5); }
        DrawTitle(x,y+hh+10,$"Sàn: dưới X/Y D{_options.SlabBottomXDiameterMm:0}@{_options.SlabBottomXSpacingMm:0} | lớp trên: {(_options.SlabCreateTop?"Có":"Không")}",12,false);
    }

    private void DrawFoundationPreview(double w, double h)
    {
        var x=45.0; var y=55.0; var planW=Math.Min(330,w*.48); var planH=Math.Min(320,h-100);
        AddRect(x,y,planW,planH,new SolidColorBrush(System.Windows.Media.Color.FromRgb(247,247,247)),Brushes.DimGray,2);
        for(var i=1;i<10;i++) AddLine(x+planW*i/10,y+12,x+planW*i/10,y+planH-12,Brushes.RoyalBlue,1);
        for(var i=1;i<8;i++) AddLine(x+12,y+planH*i/8,x+planW-12,y+planH*i/8,Brushes.RoyalBlue,1);
        AddRect(x+planW*.38,y+planH*.34,planW*.24,planH*.32,new SolidColorBrush(System.Windows.Media.Color.FromRgb(215,215,215)),Brushes.DimGray,1.5);
        var sx=x+planW+55; var sy=y+30; var sw=Math.Max(230,w-sx-35); var sh=190.0;
        AddRect(sx,sy,sw,sh,new SolidColorBrush(System.Windows.Media.Color.FromRgb(245,245,245)),Brushes.DimGray,2);
        AddLine(sx+10,sy+sh-22,sx+sw-10,sy+sh-22,Brushes.RoyalBlue,3);
        if(_options.FoundationCreateTop) AddLine(sx+10,sy+22,sx+sw-10,sy+22,Brushes.Crimson,3);
        AddRect(sx+sw*.42,sy-35,sw*.16,sh+35,new SolidColorBrush(System.Windows.Media.Color.FromArgb(80,180,180,180)),Brushes.DimGray,1.2);
        DrawTitle(x,y+planH+8,"Mặt bằng móng",12,false); DrawTitle(sx,sy+sh+8,"Mặt cắt móng",12,false);
    }

    private void DrawLayerDots(double x0, double x1, double y, int count, Brush brush)
    {
        if (count <= 0) return;
        if (count == 1) { AddDot((x0+x1)*.5,y,8,brush); return; }
        for (var i=0;i<count;i++) AddDot(x0+(x1-x0)*i/(count-1.0),y,8,brush);
    }

    private void AddRect(double x,double y,double w,double h,Brush fill,Brush stroke,double thickness)
    {
        var r=new System.Windows.Shapes.Rectangle{Width=Math.Max(0,w),Height=Math.Max(0,h),Fill=fill,Stroke=stroke,StrokeThickness=thickness};
        Canvas.SetLeft(r,x);Canvas.SetTop(r,y);_preview.Children.Add(r);
    }
    private void AddLine(double x1,double y1,double x2,double y2,Brush stroke,double thickness)
    {
        _preview.Children.Add(new System.Windows.Shapes.Line{X1=x1,Y1=y1,X2=x2,Y2=y2,Stroke=stroke,StrokeThickness=thickness});
    }
    private void AddDot(double x,double y,double d,Brush fill)
    {
        var e=new System.Windows.Shapes.Ellipse{Width=d,Height=d,Fill=fill,Stroke=Brushes.White,StrokeThickness=1};Canvas.SetLeft(e,x-d/2);Canvas.SetTop(e,y-d/2);_preview.Children.Add(e);
    }
    private void DrawTitle(double x,double y,string text,double size,bool bold)
    {
        var t=new TextBlock{Text=text,FontSize=size,FontWeight=bold?FontWeights.Bold:FontWeights.Normal,Foreground=Brushes.Black};Canvas.SetLeft(t,x);Canvas.SetTop(t,y);_preview.Children.Add(t);
    }

    private static string ModeTitle(RebarStudioMode mode) => mode switch
    {
        RebarStudioMode.Beam => "Bố trí thép dầm",
        RebarStudioMode.Column => "Bố trí thép cột",
        RebarStudioMode.Wall => "Bố trí thép tường/vách",
        RebarStudioMode.Slab => "Bố trí thép sàn",
        RebarStudioMode.Foundation => "Bố trí thép móng",
        _ => "Rebar Studio"
    };
}


