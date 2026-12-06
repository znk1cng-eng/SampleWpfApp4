namespace AutoSfcGenerator.Models;


public record DiagramCommand(string CommandName, object? Payload = null)
{
    // ================== 布局与视图指令 ==================
    public static DiagramCommand SetPlacementMode(string mode) => new("setPlacementMode", mode);
    public static DiagramCommand SetLayoutMode(string mode) => new("setLayoutMode", mode);
    public static DiagramCommand SetDirection(string direction) => new("setDirection", direction);
    public static DiagramCommand SetShowGrid(bool show) => new("setShowGrid", show);
    public static DiagramCommand SetShowNodeId(bool show) => new("setShowNodeId", show);

    // ================== 缩放控制 ==================
    public static DiagramCommand ZoomIn() => new("zoomIn");
    public static DiagramCommand ZoomOut() => new("zoomOut");
    public static DiagramCommand ZoomReset() => new("zoomReset");

    // ================== 撤销与重做 ==================
    public static DiagramCommand Undo() => new("undo");
    public static DiagramCommand Redo() => new("redo");

    // ================== 节点与连线操作 ==================
    public static DiagramCommand AddNode() => new("addNode");
    public static DiagramCommand AddNodeWithLabel(string label) => new("addNodeWithLabel", label);
    public static DiagramCommand AddJumpNode() => new("addJumpNode");
    public static DiagramCommand AddJumpNodeWithTarget(string target) => new("addJumpNodeWithTarget", target);
    public static DiagramCommand RenameSelected() => new("renameSelected");
    
    /// <summary>
    /// 重命名特定节点
    /// </summary>
    public static DiagramCommand RenameNode(string nodeId, string originalLabel, string newLabel) => 
        new("renameNode", new { nodeId, originalLabel, label = newLabel });
        
    public static DiagramCommand DeleteSelected() => new("deleteSelected");
    public static DiagramCommand ToggleNodeType() => new("toggleNodeType");
    public static DiagramCommand SetConnectMode(bool isConnectMode) => new("setConnectMode", isConnectMode);

    // ================== 检查与导出 ==================
    public static DiagramCommand ValidateDiagram() => new("validateDiagram");
    public static DiagramCommand ExportSvg() => new("exportSvg");
    public static DiagramCommand ExportPng() => new("exportPng");
}
