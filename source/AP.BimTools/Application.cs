using System.Windows.Media.Imaging;
using Autodesk.Revit.UI;
using Nice3point.Revit.Extensions.UI;
using Nice3point.Revit.Toolkit.External;
using AP.BimTools.Core;
using AP.BimTools.Architecture.Commands;
using AP.BimTools.Structure.Commands;
using AP.BimTools.Mep.Commands;
using AP.BimTools.General.Commands;

namespace AP.BimTools;

[UsedImplicitly]
public class Application : AsyncExternalApplication
{
    private const string Icon16 = "/AP.BimTools;component/RibbonIcon16.png";
    private const string Icon32 = "/AP.BimTools;component/RibbonIcon32.png";

    public override async Task OnStartupAsync()
    {
        await Host.StartAsync();
        CreateArchitectureRibbon();
        CreateStructureRibbon();
        CreateMepRibbon();
        CreateGeneralRibbon();
    }

    public override async Task OnShutdownAsync() => await Host.StopAsync();

    private void CreateArchitectureRibbon()
    {
        var model = Application.CreatePanel("Model", ProductInfo.ArchitectureTab);
        AddWithIcon<CreateFloorsFromRoomsCommand>(model, "Room ->\nFloor", "Create floors from selected room boundaries.", "CreateFloorsFromRoomsCommand");
        AddWithIcon<CreateCeilingsFromRoomsCommand>(model, "Room ->\nCeiling", "Create ceilings from selected room boundaries.", "CreateCeilingsFromRoomsCommand");
        AddWithIcon<FlipDoorFacingCommand>(model, "Flip Door\nFacing", "Flip facing of selected door instances.", "FlipDoorFacingCommand");
        AddWithIcon<FlipDoorHandCommand>(model, "Flip Door\nHand", "Flip hand of selected door instances.", "FlipDoorHandCommand");
        AddWithIcon<AllowWallJoinCommand>(model, "Allow Wall\nJoin", "Allow joins at both ends of selected walls.", "AllowWallJoinCommand");
        AddWithIcon<DisallowWallJoinCommand>(model, "Block Wall\nJoin", "Disallow joins at both ends of selected walls.", "DisallowWallJoinCommand");

        var data = Application.CreatePanel("Rooms & Marks", ProductInfo.ArchitectureTab);
        AddWithIcon<RoomAuditCommand>(data, "Room\nAudit", "Check room placement, enclosure and area.", "RoomAuditCommand");
        AddWithIcon<RenumberRoomsCommand>(data, "Number\nRooms", "Renumber selected rooms by model position.", "RenumberRoomsCommand");
        AddWithIcon<RenumberDoorsCommand>(data, "Number\nDoors", "Renumber doors by model position.", "RenumberDoorsCommand");
        AddWithIcon<RenumberWindowsCommand>(data, "Number\nWindows", "Renumber windows by model position.", "RenumberWindowsCommand");
        AddWithIcon<ExportRoomsCommand>(data, "Export\nRooms", "Export room data to CSV.", "ExportRoomsCommand");

        var select = Application.CreatePanel("Selection", ProductInfo.ArchitectureTab);
        AddWithIcon<SelectRoomsCommand>(select, "Select\nRooms", "Select rooms in the project.", "SelectRoomsCommand");
        AddWithIcon<SelectDoorsCommand>(select, "Select\nDoors", "Select door instances.", "SelectDoorsCommand");
        AddWithIcon<SelectWindowsCommand>(select, "Select\nWindows", "Select window instances.", "SelectWindowsCommand");
    }

    private void CreateStructureRibbon()
    {
        // Component-first ribbon: each host has its own visual menu.
        var elements = Application.CreatePanel("Bố trí thép", ProductInfo.StructureTab);

        var beam = AddPulldown(elements, "AP_STR_Beam", "Thép dầm", "Bố trí, kiểm tra và triển khai cốt thép dầm.", "Beam");
        AddMenuItem<BeamRebarAxisStudioCommand>(beam, "Bố trí thép dầm", "Mở Beam Rebar Studio cho dầm được chọn.", "Beam");
        AddMenuItem<ApplySavedRebarPresetCommand>(beam, "Áp dụng preset", "Áp dụng cấu hình AP-Rebar đã lưu cho dầm.", "Operations");
        AddMenuItem<SelectRebarByHostCommand>(beam, "Chọn thép theo dầm", "Chọn toàn bộ Rebar có host là dầm.", "Rebar");
        AddMenuItem<DeleteHostedRebarCommand>(beam, "Xóa thép dầm", "Xóa Rebar đang được host bởi dầm.", "Operations");
        AddMenuItem<CreateRebarDetailSectionsCommand>(beam, "Tạo mặt cắt thép dầm", "Tạo section chi tiết quanh dầm có cốt thép.", "Docs");
        AddMenuItem<CreateRebarReview3DCommand>(beam, "Kiểm tra dầm 3D", "Tạo view 3D Fine để kiểm tra cốt thép dầm.", "Rebar");
        AddMenuItem<ExportRebarBbsCommand>(beam, "Xuất BBS thép dầm", "Xuất thống kê uốn/cắt và khối lượng Rebar.", "Docs");

        var column = AddPulldown(elements, "AP_STR_Column", "Thép cột", "Bố trí, thép chờ, kiểm tra và triển khai cốt thép cột.", "Column");
        AddMenuItem<ColumnRebarStudioCommand>(column, "Bố trí thép cột", "Mở Column Rebar Studio cho cột được chọn.", "Column");
        AddMenuItem<ColumnStarterBarsCommand>(column, "Thép chờ cột -> móng", "Tạo thép chờ cột xuống móng gần nhất.", "Foundation");
        AddMenuItem<ApplySavedRebarPresetCommand>(column, "Áp dụng preset", "Áp dụng cấu hình AP-Rebar đã lưu cho cột.", "Operations");
        AddMenuItem<SelectRebarByHostCommand>(column, "Chọn thép theo cột", "Chọn toàn bộ Rebar có host là cột.", "Rebar");
        AddMenuItem<DeleteHostedRebarCommand>(column, "Xóa thép cột", "Xóa Rebar đang được host bởi cột.", "Operations");
        AddMenuItem<QuickDimColumnPlanCommand>(column, "Dim mặt bằng cột", "Dimension tim cột theo hai phương trên mặt bằng.", "Dim");
        AddMenuItem<CreateRebarDetailSectionsCommand>(column, "Tạo mặt cắt cột", "Tạo section chi tiết quanh cột có cốt thép.", "Docs");
        AddMenuItem<CreateRebarReview3DCommand>(column, "Kiểm tra cột 3D", "Tạo view 3D Fine để kiểm tra cốt thép cột.", "Rebar");

        var wall = AddPulldown(elements, "AP_STR_Wall", "Thép tường/vách", "Bố trí và kiểm tra cốt thép tường/vách.", "Wall");
        AddMenuItem<WallRebarStudioCommand>(wall, "Bố trí thép tường/vách", "Mở Wall Rebar Studio cho tường/vách được chọn.", "Wall");
        AddMenuItem<ApplySavedRebarPresetCommand>(wall, "Áp dụng preset", "Áp dụng cấu hình AP-Rebar đã lưu cho tường/vách.", "Operations");
        AddMenuItem<SelectRebarByHostCommand>(wall, "Chọn thép theo vách", "Chọn toàn bộ Rebar có host là tường/vách.", "Rebar");
        AddMenuItem<DeleteHostedRebarCommand>(wall, "Xóa thép tường/vách", "Xóa Rebar đang được host bởi tường/vách.", "Operations");
        AddMenuItem<QuickDimWallPlanCommand>(wall, "Dim tường mặt bằng", "Dimension hai mặt của tường thẳng.", "Dim");
        AddMenuItem<CreateRebarDetailSectionsCommand>(wall, "Tạo mặt cắt vách", "Tạo section chi tiết quanh tường/vách có cốt thép.", "Docs");
        AddMenuItem<CreateRebarReview3DCommand>(wall, "Kiểm tra vách 3D", "Tạo view 3D Fine để kiểm tra cốt thép tường/vách.", "Rebar");

        var slab = AddPulldown(elements, "AP_STR_Slab", "Thép sàn", "Bố trí và kiểm tra cốt thép sàn.", "Slab");
        AddMenuItem<SlabRebarStudioCommand>(slab, "Bố trí thép sàn", "Tạo thép lớp trên/dưới theo X/Y cho sàn.", "Slab");
        AddMenuItem<ApplySavedRebarPresetCommand>(slab, "Áp dụng preset", "Áp dụng cấu hình AP-Rebar đã lưu cho sàn.", "Operations");
        AddMenuItem<SelectRebarByHostCommand>(slab, "Chọn thép theo sàn", "Chọn toàn bộ Rebar có host là sàn.", "Rebar");
        AddMenuItem<DeleteHostedRebarCommand>(slab, "Xóa thép sàn", "Xóa Rebar đang được host bởi sàn.", "Operations");
        AddMenuItem<CreateRebarDetailSectionsCommand>(slab, "Tạo mặt cắt sàn", "Tạo section chi tiết quanh sàn có cốt thép.", "Docs");
        AddMenuItem<CreateRebarReview3DCommand>(slab, "Kiểm tra sàn 3D", "Tạo view 3D Fine để kiểm tra cốt thép sàn.", "Rebar");

        var foundation = AddPulldown(elements, "AP_STR_Foundation", "Thép móng", "Bố trí, thép chờ, kiểm tra và triển khai cốt thép móng.", "Foundation");
        AddMenuItem<FoundationRebarStudioCommand>(foundation, "Bố trí thép móng", "Tạo thép lớp trên/dưới theo X/Y cho móng.", "Foundation");
        AddMenuItem<ColumnStarterBarsCommand>(foundation, "Tạo thép chờ cột", "Tạo thép chờ cột vào móng gần nhất.", "Column");
        AddMenuItem<ApplySavedRebarPresetCommand>(foundation, "Áp dụng preset", "Áp dụng cấu hình AP-Rebar đã lưu cho móng.", "Operations");
        AddMenuItem<SelectRebarByHostCommand>(foundation, "Chọn thép theo móng", "Chọn toàn bộ Rebar có host là móng.", "Rebar");
        AddMenuItem<DeleteHostedRebarCommand>(foundation, "Xóa thép móng", "Xóa Rebar đang được host bởi móng.", "Operations");
        AddMenuItem<QuickDimPilePlanCommand>(foundation, "Dim cọc mặt bằng", "Dimension tim cọc theo hai phương.", "Dim");
        AddMenuItem<RenumberFoundationsCommand>(foundation, "Đánh số móng", "Đánh lại số Mark cho móng kết cấu.", "Marks");
        AddMenuItem<CreateRebarDetailSectionsCommand>(foundation, "Tạo mặt cắt móng", "Tạo section chi tiết quanh móng có cốt thép.", "Docs");

        var common = Application.CreatePanel("Rebar chung", ProductInfo.StructureTab);
        AddWithIcon<RebarStudioCommand>(common, "Rebar\nStudio", "Cấu hình và bố trí thép cho nhiều loại cấu kiện được chọn.", "Rebar");

        var operations = AddPulldown(common, "AP_Rebar_Operations", "Chỉnh sửa", "Công cụ chỉnh sửa và lựa chọn cốt thép.", "Operations");
        AddMenuItem<SetRebarSpacingCommand>(operations, "Đặt khoảng cách thép", "Đặt Maximum Spacing cho shape-driven Rebar set.", "Operations");
        AddMenuItem<RenumberRebarCommand>(operations, "Đánh số thép", "Đánh lại Mark cho Rebar.", "Marks");
        AddMenuItem<SelectApRebarCommand>(operations, "Chọn AP-Rebar", "Chọn Rebar do AP-Rebar tạo.", "Rebar");
        AddMenuItem<RebarSolidCommand>(operations, "Hiện Rebar Solid", "Hiện Rebar dạng solid trong view 3D.", "Rebar");
        AddMenuItem<RebarUnobscuredCommand>(operations, "Hiện Rebar xuyên host", "Đặt Rebar unobscured trong view hiện tại.", "Rebar");

        var docs = AddPulldown(common, "AP_Rebar_Docs", "Bản vẽ & BBS", "Thống kê, kiểm tra 3D và triển khai hồ sơ Rebar.", "Docs");
        AddMenuItem<ExportRebarBbsCommand>(docs, "Xuất BBS", "Xuất bar bending schedule và khối lượng thép.", "Docs");
        AddMenuItem<CreateRebarScheduleCommand>(docs, "Rebar Schedule", "Tạo native Revit Rebar Schedule.", "Docs");
        AddMenuItem<CreateRebarReview3DCommand>(docs, "Rebar Review 3D", "Tạo view 3D Fine quanh cấu kiện có thép.", "Rebar");
        AddMenuItem<CreateRebarDetailSectionsCommand>(docs, "Tạo Detail Sections", "Tạo section chi tiết cho cấu kiện được chọn.", "Docs");
        AddMenuItem<RebarAuditDetailedCommand>(docs, "Rebar Audit", "Kiểm tra host, mark, quantity và total length.", "QA");
        AddMenuItem<RebarReportCommand>(docs, "Rebar Report", "Xuất thuộc tính và số lượng Rebar.", "Docs");

        var dimensions = Application.CreatePanel("Dim / Tag", ProductInfo.StructureTab);
        var dimMenu = AddPulldown(dimensions, "AP_QuickDim", "Dim, Tag", "Dimension nhanh theo cấu kiện và datum.", "Dim");
        AddMenuItem<QuickDimGridCommand>(dimMenu, "Dim Grid", "Tạo chained dimensions cho nhóm Grid thẳng.", "Dim");
        AddMenuItem<QuickDimLevelCommand>(dimMenu, "Dim Level", "Tạo chained dimensions cho Level.", "Dim");
        AddMenuItem<QuickDimWallPlanCommand>(dimMenu, "Dim tường mặt bằng", "Dimension hai mặt tường thẳng.", "Wall");
        AddMenuItem<QuickDimPilePlanCommand>(dimMenu, "Dim cọc mặt bằng", "Dimension tim cọc theo hai phương.", "Foundation");
        AddMenuItem<QuickDimColumnPlanCommand>(dimMenu, "Dim cột mặt bằng", "Dimension tim cột theo hai phương.", "Column");

        var management = Application.CreatePanel("Kết cấu", ProductInfo.StructureTab);
        var modelMenu = AddPulldown(management, "AP_STR_Model", "Model", "Công cụ model kết cấu.", "Structure");
        AddMenuItem<AllowBeamJoinsCommand>(modelMenu, "Cho phép nối dầm", "Allow joins tại đầu dầm.", "Beam");
        AddMenuItem<DisallowBeamJoinsCommand>(modelMenu, "Khóa nối dầm", "Disallow joins tại đầu dầm.", "Beam");
        AddMenuItem<ZeroBeamOffsetsCommand>(modelMenu, "Đưa offset dầm về 0", "Đặt end elevation offset của dầm về 0.", "Beam");
        AddMenuItem<JoinSelectedGeometryCommand>(modelMenu, "Join Geometry", "Join hai phần tử đầu tiên được chọn.", "Structure");

        var marksMenu = AddPulldown(management, "AP_STR_Marks", "Marks", "Đánh số cấu kiện kết cấu.", "Marks");
        AddMenuItem<RenumberColumnsCommand>(marksMenu, "Đánh số cột", "Đánh lại Mark cho cột.", "Column");
        AddMenuItem<RenumberBeamsCommand>(marksMenu, "Đánh số dầm", "Đánh lại Mark cho dầm.", "Beam");
        AddMenuItem<RenumberFoundationsCommand>(marksMenu, "Đánh số móng", "Đánh lại Mark cho móng.", "Foundation");

        var qaMenu = AddPulldown(management, "AP_STR_QA", "QA/QC", "Kiểm tra và chọn nhanh cấu kiện kết cấu.", "QA");
        AddMenuItem<StructuralAuditCommand>(qaMenu, "Structure Audit", "Kiểm tra nội dung model kết cấu.", "QA");
        AddMenuItem<SelectStructuralColumnsCommand>(qaMenu, "Chọn cột", "Chọn structural columns.", "Column");
        AddMenuItem<SelectFramingCommand>(qaMenu, "Chọn dầm", "Chọn structural framing.", "Beam");
        AddMenuItem<SelectFoundationsCommand>(qaMenu, "Chọn móng", "Chọn structural foundations.", "Foundation");
        AddMenuItem<ExportStructureCommand>(qaMenu, "Xuất dữ liệu kết cấu", "Xuất dữ liệu cấu kiện kết cấu.", "Docs");
    }

    private void CreateMepRibbon()
    {
        var connect = Application.CreatePanel("Connect", ProductInfo.MepTab);
        AddWithIcon<ConnectTwoElementsCommand>(connect, "Connect\nNearest", "Connect the nearest open end connectors of two selected MEP elements.", "ConnectTwoElementsCommand");
        AddWithIcon<SetOffsetCommand>(connect, "Set\nOffset", "Set offset in millimetres for selected MEP curves.", "SetOffsetCommand");

        var qa = Application.CreatePanel("QA/QC", ProductInfo.MepTab);
        AddWithIcon<MepAuditCommand>(qa, "MEP\nAudit", "Audit MEP curves, fittings and open connectors.", "MepAuditCommand");
        AddWithIcon<SelectOpenConnectorOwnersCommand>(qa, "Open\nConnectors", "Select elements that contain open end connectors.", "SelectOpenConnectorOwnersCommand");
        AddWithIcon<OpenConnectorReportCommand>(qa, "Connector\nReport", "Export open connectors to CSV.", "OpenConnectorReportCommand");
        AddWithIcon<FittingAuditCommand>(qa, "Fitting\nAudit", "Find MEP fittings with unconnected ends.", "FittingAuditCommand");
        AddWithIcon<MepClashCommand>(qa, "Quick\nClash", "Bounding-box clash screen between MEP and architecture/structure.", "MepClashCommand");
        AddWithIcon<SpaceAuditCommand>(qa, "Space\nAudit", "Audit placed MEP spaces.", "SpaceAuditCommand");

        var select = Application.CreatePanel("Selection", ProductInfo.MepTab);
        AddWithIcon<SelectPipesCommand>(select, "Select\nPipes", "Select all pipes.", "SelectPipesCommand");
        AddWithIcon<SelectDuctsCommand>(select, "Select\nDucts", "Select all ducts.", "SelectDuctsCommand");
        AddWithIcon<SelectConduitsCommand>(select, "Select\nConduits", "Select all conduits.", "SelectConduitsCommand");
        AddWithIcon<SelectCableTraysCommand>(select, "Select Cable\nTrays", "Select all cable trays.", "SelectCableTraysCommand");
        AddWithIcon<SelectSpacesCommand>(select, "Select\nSpaces", "Select all MEP spaces.", "SelectSpacesCommand");

        var data = Application.CreatePanel("Data", ProductInfo.MepTab);
        AddWithIcon<SystemReportCommand>(data, "System\nReport", "Export MEP system/category data.", "SystemReportCommand");
        AddWithIcon<ExportMepCommand>(data, "Export\nMEP", "Export MEP element data.", "ExportMepCommand");
    }

    private void CreateGeneralRibbon()
    {
        var qa = Application.CreatePanel("QA/QC", ProductInfo.GeneralTab);
        AddWithIcon<ModelHealthCommand>(qa, "Model\nHealth", "Project health dashboard: warnings, imports, links, views and model content.", "ModelHealthCommand");
        AddWithIcon<WarningSummaryCommand>(qa, "Warning\nSummary", "Summarize Revit warnings.", "WarningSummaryCommand");
        AddWithIcon<LinkReportCommand>(qa, "Link\nReport", "Report RVT links and statuses.", "LinkReportCommand");
        AddWithIcon<CadImportReportCommand>(qa, "CAD\nReport", "Report imported and linked CAD instances.", "CadImportReportCommand");
        AddWithIcon<CoordinatesReportCommand>(qa, "Project\nCoordinates", "Report project location transform values.", "CoordinatesReportCommand");

        var selection = Application.CreatePanel("Selection", ProductInfo.GeneralTab);
        AddWithIcon<SelectSameCategoryCommand>(selection, "Same\nCategory", "Select all elements with the same category as a seed element.", "SelectSameCategoryCommand");
        AddWithIcon<SelectSameTypeCommand>(selection, "Same\nType", "Select all elements of the same Revit type as a seed element.", "SelectSameTypeCommand");
        AddWithIcon<PinSelectedCommand>(selection, "Pin", "Pin selected elements where supported.", "PinSelectedCommand");
        AddWithIcon<UnpinSelectedCommand>(selection, "Unpin", "Unpin selected elements where supported.", "UnpinSelectedCommand");
        AddWithIcon<IsolateSelectedCommand>(selection, "Isolate", "Temporarily isolate selected elements.", "IsolateSelectedCommand");
        AddWithIcon<ResetTempViewCommand>(selection, "Reset Temp\nView", "Reset temporary hide/isolate.", "ResetTempViewCommand");

        var docs = Application.CreatePanel("Documentation", ProductInfo.GeneralTab);
        AddWithIcon<PrefixViewsCommand>(docs, "Prefix\nViews", "Add a prefix to selected views.", "PrefixViewsCommand");
        AddWithIcon<PrefixSheetsCommand>(docs, "Prefix\nSheets", "Add a prefix to selected sheets.", "PrefixSheetsCommand");
        AddWithIcon<ExportSelectionCommand>(docs, "Export\nSelection", "Export selected element data to CSV.", "ExportSelectionCommand");

        var tools = Application.CreatePanel("Tools", ProductInfo.GeneralTab);
        AddWithIcon<PurgeUnusedCommand>(tools, "Purge\nUnused", "Open Revit Purge Unused command.", "PurgeUnusedCommand");
        AddWithIcon<AboutCommand>(tools, "About\nAP", "About AP-BIM Tools.", "AboutCommand");
    }

    private static void Add<T>(RibbonPanel panel, string text, string tooltip) where T : ExternalCommand, new()
        => AddWithIcon<T>(panel, text, tooltip, null);

    private static void AddWithIcon<T>(RibbonPanel panel, string text, string tooltip, string? iconName) where T : ExternalCommand, new()
    {
        var button = panel.AddPushButton<T>(text);
        button.Image = LoadIcon(iconName, 16);
        button.LargeImage = LoadIcon(iconName, 32);
        button.ToolTip = tooltip;
    }

    private static PulldownButton AddPulldown(RibbonPanel panel, string name, string text, string tooltip, string iconName)
    {
        var menu = panel.AddItem(new PulldownButtonData(name, text)) as PulldownButton
                   ?? throw new InvalidOperationException($"Could not create ribbon menu {name}.");
        menu.Image = LoadIcon(iconName, 16);
        menu.LargeImage = LoadIcon(iconName, 32);
        menu.ToolTip = tooltip;
        return menu;
    }

    private static void AddMenuItem<T>(PulldownButton menu, string text, string tooltip, string iconName) where T : ExternalCommand, new()
    {
        var type = typeof(T);
        var data = new PushButtonData(type.Name, text, type.Assembly.Location, type.FullName!);
        var button = menu.AddPushButton(data);
        button.Image = LoadIcon(iconName, 16);
        button.LargeImage = LoadIcon(iconName, 32);
        button.ToolTip = tooltip;
    }

    private static BitmapImage LoadIcon(string? iconName, int size)
    {
        var file = iconName is null ? $"RibbonIcon{size}.png" : $"Icon{iconName}{size}.png";

        try
        {
            return new BitmapImage(new Uri($"pack://application:,,,/AP.BimTools;component/{file}", UriKind.Absolute));
        }
        catch
        {
            try
            {
                return new BitmapImage(new Uri($"pack://application:,,,/AP.BimTools;component/RibbonIcon{size}.png", UriKind.Absolute));
            }
            catch
            {
                // Never block Revit startup because of a missing/corrupt ribbon image.
                return new BitmapImage();
            }
        }
    }
}


