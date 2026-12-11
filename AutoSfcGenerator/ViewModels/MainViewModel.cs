using AutoSfcGenerator.Contracts.Services;
using AutoSfcGenerator.Contracts.ViewModels;
using AutoSfcGenerator.Core.Models;
using AutoSfcGenerator.Generator.Contracts.Services;
using AutoSfcGenerator.Models;
using AutoSfcGenerator.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ControlzEx.Standard;
using Microsoft.Extensions.Options;
using Microsoft.Web.WebView2.Wpf;
using Microsoft.Win32;
using System;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Data;
using System.Windows.Threading;
using System.Text;
using System.Text.Json;


namespace AutoSfcGenerator.ViewModels;

public partial class MainViewModel : ObservableObject,INavigationAware
{
        private readonly OesXmlParserService _parserService;
        private readonly OesXmlFileService _oesFileService;           
        private readonly ISharedDataService _sharedDataService;
        private readonly IUserSettingsService _userSettingsService;
        private readonly IMainService _mainService;
        private readonly ISfcGenerateService _tableGenerateService;
// [新增] 图形编辑器服务接口
    private IFlowchartEditor _editorService;
    private readonly DispatcherTimer _diagramSyncTimer;
    private bool _isSyncingFromDiagram;
    private bool _isUpdatingRelations;
    private bool _isValidatingDiagram;
    private bool _isGeneratingXml;
    private bool _isNodeDialogOpen;
    private string _tableGeneratedCode;
    private readonly AutoSfcGenerator.Contracts.Services.IPlcNodeCsvService _plcNodeCsvService;
    private IReadOnlyList<PeripheralDefinition> _plcPeripheralCatalog = Array.Empty<PeripheralDefinition>();
    public ObservableCollection<PlcNodeModel> PlcNodes { get; } = new();
    public ListCollectionView FilteredPlcNodes { get; }
    public IReadOnlyList<string> PlcNodeTypeFilters { get; } = new[] { "全部" }
        .Concat(PlcNodeModel.AvailableTypes.Select(type => type.ToString())).ToArray();
    private string _selectedPlcNodeTypeFilter = "全部";
    public string SelectedPlcNodeTypeFilter
    {
        get => _selectedPlcNodeTypeFilter;
        set
        {
            if (!SetProperty(ref _selectedPlcNodeTypeFilter, value)) return;
            FilteredPlcNodes.Refresh();
            if (SelectedPlcNode != null && !FilteredPlcNodes.Contains(SelectedPlcNode))
                SelectedPlcNode = null;
        }
    }
    private PlcNodeModel _selectedPlcNode;
    public PlcNodeModel SelectedPlcNode
    {
        get => _selectedPlcNode;
        set
        {
            if (SetProperty(ref _selectedPlcNode, value))
                DeletePlcNodeCommand.NotifyCanExecuteChanged();
        }
    }
    public IRelayCommand AddPlcNodeCommand { get; }
    public IRelayCommand DeletePlcNodeCommand { get; }
    public IRelayCommand ClearPlcNodesCommand { get; }
    public IAsyncRelayCommand ImportPlcNodesCommand { get; }
    public IAsyncRelayCommand ImportOesPlcNodesCommand { get; }
    public IAsyncRelayCommand ExportPlcNodesCommand { get; }
    public IAsyncRelayCommand SetExamplePlcNodesCommand { get; }
    public IAsyncRelayCommand SetExampleCode1Command { get; }
    public IAsyncRelayCommand SetExampleCode2Command { get; }
    public IAsyncRelayCommand SetExampleCode3Command { get; }
        private bool _mermaidDataChanged = false;
        private string _plcProgramFolder ;
        private string _sequenceFullName ;
        private string _actTwincatFilePath ;
        // Optimization: Use a callback to output logs instead of Console.WriteLine
        private readonly IOptions<AppConfig> _appConfig;
        public ObservableCollection<OpConItem> TreeData { get; } = new();
        public ObservableCollection<string> SharedLogs { get; } = new ObservableCollection<string>();
        public int generateCount = 0;
        [ObservableProperty]
        private string _oesXmlInput;
        [ObservableProperty]
        private string _mermaidHtmlSource;
        [ObservableProperty]
        private string _oesFilePath;

        [ObservableProperty]
        private string _sequenceName;
        [ObservableProperty] private string _filePath;
        [ObservableProperty]
        private string _oesXmlFilePath;
        [ObservableProperty]
        private string _twincatFilePath;
        [ObservableProperty]
        private string _defaultTwincatFilePath;
        [ObservableProperty]
        private string _exportSfcXmlFilePath;
        [ObservableProperty]
        private TwinCatIDEType _selectedTwinCatType;
        [ObservableProperty]
        private PlcOpenSequenceFolderType _selectedPlcOpenSequenceFolder;
        [ObservableProperty]
        private string _sfcPousName= "MainSfc";
        [ObservableProperty]
        private string _node;
        [ObservableProperty]
        private string _previousNode;
        [ObservableProperty]
        private string _nextNode;
        [ObservableProperty]
        private string _treeFileFolder ;
        private ProjectShareDataModels _projectData;
        [ObservableProperty]
        private List<PeripheralConfig> _actBmkConfig;
    // New: Display the full path of the currently selected item in the tree
    [ObservableProperty] private string _sequenceFolderPath;
    [ObservableProperty]
        private string _sfcGeneratedFilePath= "C:\\Project\\AutomationInterface\\program\\AutoSequenceGernerator\\SqM_Station_Home.xml";
    // New: For entering a new node name
    [ObservableProperty] private string _newItemName; 

    // ================== 下拉框选项集合 ==================
    public ObservableCollection<string> DirectionOptions { get; } = new() { "TD", "LR", "RL", "BT" };
    public ObservableCollection<string> PlacementOptions { get; } = new() { "Auto", "Manual" };
    public ObservableCollection<string> LayoutOptions { get; } = new() { "Hierarchical", "Adaptive" };

    // ================== 布局与视图状态属性 (MVVM Toolkit 7.1.2 兼容写法) ==================
    private string _diagramDirection = "TD";
    public string DiagramDirection
    {
        get => _diagramDirection;
        set { if (SetProperty(ref _diagramDirection, value)) _editorService?.ExecuteAsync(DiagramCommand.SetDirection(value)); }
    }

    private string _placementMode = "Auto";
    public string PlacementMode
    {
        get => _placementMode;
        set { if (SetProperty(ref _placementMode, value)) _editorService?.ExecuteAsync(DiagramCommand.SetPlacementMode(value.ToLowerInvariant())); }
    }

    private string _layoutMode = "Hierarchical";
    public string LayoutMode
    {
        get => _layoutMode;
        set { if (SetProperty(ref _layoutMode, value)) _editorService?.ExecuteAsync(DiagramCommand.SetLayoutMode(value.ToLowerInvariant())); }
    }

    private bool _showGrid = false;
    public bool ShowGrid
    {
        get => _showGrid;
        set { if (SetProperty(ref _showGrid, value)) _editorService?.ExecuteAsync(DiagramCommand.SetShowGrid(value)); }
    }

    private bool _showNodeId = false;
    public bool ShowNodeId
    {
        get => _showNodeId;
        set { if (SetProperty(ref _showNodeId, value)) _editorService?.ExecuteAsync(DiagramCommand.SetShowNodeId(value)); }
    }

    private bool _isConnectMode = false;
    public bool IsConnectMode
    {
        get => _isConnectMode;
        set { if (SetProperty(ref _isConnectMode, value)) _editorService?.ExecuteAsync(DiagramCommand.SetConnectMode(value)); }
    }
    // 1. IsBusy
    private bool _isBusy;
    public bool IsBusy
    {
        get => _isBusy;
        set
        {
            if (SetProperty(ref _isBusy, value))
            {
                // Manually invoke change logic
                OnIsBusyChanged(value);
            }
        }
    }    // 2. SelectedItem
    private OpConItem _selectedItem;
    public OpConItem SelectedItem
    {
        get => _selectedItem;
        set
        {
            if (SetProperty(ref _selectedItem, value))
            {
                // Manually invoke change logic
                OnSelectedItemChanged(value);
            }
        }
    }

        private string _sharedStatus = "Ready";
        public string SharedStatus
        {
            get => _sharedStatus;
            private set => SetProperty(ref _sharedStatus, value);
        }

    // --- Internal State Tracking ---
    // Used to record the last selected object to unsubscribe from events when switching
    private OpConItem _trackedItem;

    // --- Hooks and Events ---
    private async void OnSelectedItemChanged(OpConItem value)
    {
        _diagramSyncTimer.Stop();
        if (_trackedItem != null)
        {
            _trackedItem.PropertyChanged -= OnSelectedItemPropertyChanged;
        }

        // 1. Set Sequence Name (keep original logic)
        SequenceName = (value?.Type == ItemType.Chain) ? value.Name : string.Empty;

        // 2. New: Calculate and set Folder Path
        if (value != null)
        {
            // If it's a Sequence (Chain), the path does not include its own name, only showing the folder level it's in
            // If it's a Unit (Folder), keep its own name, showing the full path
            bool excludeTargetName = value.Type == ItemType.Chain;
            
            // Start recursive path search from the root node
            if (SelectedPlcOpenSequenceFolder == PlcOpenSequenceFolderType.NEW_ADD_TREE)
            { 
              string path = BuildItemPath(TreeData, value, excludeTargetName);
              SequenceFolderPath = path?.Replace(" ", "") ?? ""; 
            }
            else if ((SelectedPlcOpenSequenceFolder == PlcOpenSequenceFolderType.NEXEED_TREE) && (SequenceName != null) && (SequenceName != ""))
            { 
              _actTwincatFilePath = GetTwincatFilePath();
              _sequenceFullName = SequenceName + ".TcPOU";
              _plcProgramFolder = System.IO.Path.GetDirectoryName(_actTwincatFilePath) ;
              List<string> filePath = FindFiles(_plcProgramFolder,  _sequenceFullName);//todo
              if (filePath.Count > 0) 
              {
              string fullPath = System.IO.Path.GetDirectoryName(filePath[0]);
              // Intercept the path according to the name of the first node of TreeData
              int index = fullPath.IndexOf(TreeData[0].Name);
              string path = fullPath.Substring(index); 
              SequenceFolderPath = path?.Replace(" ", "") ?? ""; 
              }
              else
              {
                //TODO: add warning: Can't find the sequence file in plc project folder, check folder setting
                SequenceFolderPath = "";
              }
            }
            else
            { 
              SequenceFolderPath = ""; 
            }
        
        }
        else
        {
            SequenceFolderPath = string.Empty;
        }

        // 3. Refresh command state
        SetExampleCode1Command.NotifyCanExecuteChanged();
        SetExampleCode2Command.NotifyCanExecuteChanged();
        SetExampleCode3Command.NotifyCanExecuteChanged();
        DeleteItemCommand.NotifyCanExecuteChanged();
        TableGenerateCommand.NotifyCanExecuteChanged();
        ValidateDiagramCommand.NotifyCanExecuteChanged();
        ImportToTwincatCommand.NotifyCanExecuteChanged();
        SequenceName = (value?.Type == ItemType.Chain) ? value.Name : string.Empty;
        _mermaidDataChanged = false;
        _trackedItem = value;
        if (_trackedItem != null)
        {
            _trackedItem.PropertyChanged += OnSelectedItemPropertyChanged;
        }
        await SyncSelectedDiagramAsync();
    }

    private void OnSelectedItemPropertyChanged(object sender, PropertyChangedEventArgs args)
    {
        // 1. 防止死循环：如果正在从图表反向同步，或者触发事件的不是当前选中的节点，直接忽略
        if (_isSyncingFromDiagram || sender != SelectedItem) return;
    
        // 2. 正向判断：明确指定只有当 MermainCode 发生改变时才执行
        if (args.PropertyName == nameof(OpConItem.MermainCode))
        {
            // 标记数据已经修改（非常重要，对应你 OnSelectedItemChanged 里的 _seqenceDataChanged = false）
            _mermaidDataChanged = true;
            UpdateRelationsFromCode(SelectedItem.MermainCode);
            // 重置并启动防抖定时器，延迟触发 WebView2 的刷新
            _diagramSyncTimer.Stop();
            _diagramSyncTimer.Start();
        }
    }
    private async Task SyncSelectedDiagramAsync(bool updateRelations = false)
    {
        try
        {
            var code = SelectedItem?.MermainCode;
            if (updateRelations && code != _tableGeneratedCode) UpdateRelationsFromCode(code);
            if (_editorService == null) return;
            await _editorService.SetDiagramAsync(string.IsNullOrWhiteSpace(code) ? "graph TD\n" : code);
        }
        catch (Exception ex)
        {
            SharedStatus = $"图形同步失败: {ex.Message}";
            SharedLogs.Add(SharedStatus);
        }
    }
    
    private void UpdateRelationsFromCode(string code)
    {
        if (SelectedItem == null || _isUpdatingRelations) return;
        _isUpdatingRelations = true;
        try
        {
            var result = MermaidRelationsParser.GenerateSummaryResult(code ?? string.Empty);
            foreach (var row in result.Rows)
            {
                var node = PlcNodes.FirstOrDefault(candidate => string.Equals(candidate.Name, row.ObjectNameActionIoName, StringComparison.OrdinalIgnoreCase));
                var node1 = PlcNodes.FirstOrDefault(candidate => string.Equals(candidate.Name, row.BMK, StringComparison.OrdinalIgnoreCase));
                if (node != null)
                { 
                    if (!string.IsNullOrWhiteSpace(node.BMK) && string.IsNullOrWhiteSpace(row.BMK))    row.BMK = node.BMK;
                    if (!string.IsNullOrWhiteSpace(node.Comment))    row.Comments = node.Comment;
                }
                else if (node1 != null)
                {
                    if (!string.IsNullOrWhiteSpace(node1.BMK) && string.IsNullOrWhiteSpace(row.BMK))    row.BMK = node1.BMK;
                    if (!string.IsNullOrWhiteSpace(node1.Comment))  row.Comments = node1.Comment;
                }
            }
            SelectedItem.RelationData = new ObservableCollection<RelationsSummaryRow>(result.Rows);
        }
        catch (Exception ex)
        {
            SharedStatus = $"UpdateRelationsFromCode failed: {ex.Message}";
            SharedLogs.Add(SharedStatus);
        }
        finally
        {
           //MessageBox.Show("UpdateRelationsFromCode failed", "Tip");
            _isUpdatingRelations = false;
        }
    }

    // --- Find the step chain path in the TwinCAT program
    public static List<string> FindFiles(string rootPath, string fileName)
    {
        return Directory.GetFiles(rootPath, fileName, SearchOption.AllDirectories)
                        .ToList();
    }
    // --- New: Recursive path search algorithm ---
    private string BuildItemPath(IEnumerable<OpConItem> nodes, OpConItem target, bool excludeTarget)
    {
        if (nodes == null) return null;

        foreach (var node in nodes)
        {
            // Found the target
            if (node == target) 
                return excludeTarget ? "" : node.Name;

            // Recursively find child nodes
            string childPath = BuildItemPath(node.Children, target, excludeTarget);
            
            // If the path was found in the child nodes
            if (childPath != null) 
            {
                // If childPath is an empty string (meaning the child node is the target and was excluded), return the current node name directly
                if (string.IsNullOrEmpty(childPath)) return node.Name;
                
                // Otherwise, concatenate
                return $"{node.Name} \\ {childPath}";
            }
        }
        return null; // Not found in this branch
    }

    private void OnIsBusyChanged(bool value) => GenerateTreeCommand.NotifyCanExecuteChanged();



    // Manually define command properties, specifying the type
    public IRelayCommand PickFileCommand { get; }
    public IAsyncRelayCommand GenerateTreeCommand { get; }
    public IAsyncRelayCommand TableGenerateCommand { get; }
    public IRelayCommand CloseProjectCommand { get; } // New
    // New: Menu bar commands
    public IAsyncRelayCommand OpenProjectCommand { get; }
    public IAsyncRelayCommand SaveProjectCommand { get; }
    public IRelayCommand HelpCommand { get; }
    public IAsyncRelayCommand OpenTwincatCommand { get; }
    public IAsyncRelayCommand ImportToTwincatCommand { get; }
    // New: Tree operation commands
    public IRelayCommand AddUnitCommand { get; }
    public IRelayCommand AddSequenceCommand { get; }
    public IRelayCommand DeleteItemCommand { get; }
// [新增] 图形编辑器专用命令 (通过 RelayCommand 映射到 IFlowchartEditor)
    public IAsyncRelayCommand ZoomInCommand { get; }
    public IAsyncRelayCommand ZoomOutCommand { get; }
    public IAsyncRelayCommand UndoCommand { get; }
    public IAsyncRelayCommand RedoCommand { get; }
    public IAsyncRelayCommand AddGraphNodeCommand { get; }
    public IAsyncRelayCommand AddJumpNodeCommand { get; }
    public IAsyncRelayCommand RenameSelectedNodeCommand { get; }
    public IAsyncRelayCommand ToggleNodeTypeCommand { get; }
    public IAsyncRelayCommand DeleteSelectedNodeCommand { get; }
    public IAsyncRelayCommand ValidateDiagramCommand { get; }
    public IAsyncRelayCommand ExportSvgCommand { get; }
    public IAsyncRelayCommand ExportPngCommand { get; }
    public WebView2 WebView
    {
        get;
        set;
    }

// 注意：构造函数中移除了 IMermaidHtmlService 和 IMermaidEditService
    public MainViewModel(IMainService mainService, IOptions<AppConfig> appConfig, IUserSettingsService userSettingsService,
                         ISharedDataService sharedDataService, ISfcGenerateService tableGenerateService,
                         AutoSfcGenerator.Contracts.Services.IPlcNodeCsvService plcNodeCsvService,
                         AutoSfcGenerator.Services.IPeripheralCatalogService peripheralCatalogService)
    {
        _plcNodeCsvService = plcNodeCsvService;
        FilteredPlcNodes = new ListCollectionView(PlcNodes);
        FilteredPlcNodes.Filter = item => SelectedPlcNodeTypeFilter == "全部" ||
            ((PlcNodeModel)item).NodeType.ToString() == SelectedPlcNodeTypeFilter;
        FilteredPlcNodes.LiveFilteringProperties.Add(nameof(PlcNodeModel.NodeType));
        FilteredPlcNodes.IsLiveFiltering = true;
        AddPlcNodeCommand = new RelayCommand(AddPlcNode);
        DeletePlcNodeCommand = new RelayCommand(DeletePlcNode, () => SelectedPlcNode != null);
        ClearPlcNodesCommand = new RelayCommand(ClearPlcNodes, CanClearPlcNodes);
        ImportPlcNodesCommand = new AsyncRelayCommand(ImportPlcNodesAsync);
        ImportOesPlcNodesCommand = new AsyncRelayCommand(ImportOesPlcNodesAsync);
        ExportPlcNodesCommand = new AsyncRelayCommand(ExportPlcNodesAsync, () => PlcNodes.Count > 0);
        SetExamplePlcNodesCommand = new AsyncRelayCommand(SetExamplePlcNodesAsync);
        SetExampleCode1Command = new AsyncRelayCommand(() => SetExampleCodeAsync("diagramExample1.mmd"), CanOperateOnItem);
        SetExampleCode2Command = new AsyncRelayCommand(() => SetExampleCodeAsync("diagramExample2.mmd"), CanOperateOnItem);
        SetExampleCode3Command = new AsyncRelayCommand(() => SetExampleCodeAsync("diagramExample3.mmd"), CanOperateOnItem);
        var catalog = peripheralCatalogService.Load(Path.Combine(AppContext.BaseDirectory, "Configs", "PeripheralsData.json"));
        _plcPeripheralCatalog = catalog.Items;
        if (!catalog.Success) SharedLogs.Add($"外设配置加载失败: {catalog.Error}");
        PlcNodes.CollectionChanged += (sender, args) =>
        {
            if (args.NewItems != null)
                foreach (PlcNodeModel node in args.NewItems) node.SetPeripheralCatalog(_plcPeripheralCatalog);
            ExportPlcNodesCommand.NotifyCanExecuteChanged();
            ClearPlcNodesCommand.NotifyCanExecuteChanged();
        };
        _diagramSyncTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
        _diagramSyncTimer.Tick += async (sender, args) =>
        {
            _diagramSyncTimer.Stop();
            await SyncSelectedDiagramAsync(true);
        };
        _sharedDataService = sharedDataService;
        _userSettingsService = userSettingsService;
        _tableGenerateService = tableGenerateService;
        _oesFileService = new OesXmlFileService();
        _appConfig = appConfig;
        _mainService = mainService;
        LoadUserSettings();
        //oes model tree
        _parserService = new OesXmlParserService();
        // Initialize commands in the constructor
        //ImportFileCommand = new AsyncRelayCommand(ImportFile);
        TableGenerateCommand = new AsyncRelayCommand(TableGenerateXml, CanOperateOnItem);
        // Associate execution method and predicate method (GenerateTree and CanGenerateTree)
        PickFileCommand = new RelayCommand(ExecutePickOesXmlFile);
        GenerateTreeCommand = new AsyncRelayCommand(ExecuteGenerateTree, CanGenerate);
        CloseProjectCommand = new RelayCommand(ExecuteCloseProject); // New
        // --- Initialize new menu commands ---
        OpenProjectCommand = new AsyncRelayCommand(ExecuteOpenProject);
        SaveProjectCommand = new AsyncRelayCommand(ExecuteSaveProject);
        HelpCommand = new RelayCommand(Help);
        OpenTwincatCommand = new AsyncRelayCommand(OpenTwincat);
        ImportToTwincatCommand = new AsyncRelayCommand(ImportTwincat, CanOperateOnItem);
        // Initialize tree operation commands
        AddUnitCommand = new RelayCommand(ExecuteAddUnit);
        AddSequenceCommand = new RelayCommand(ExecuteAddSequence);
        DeleteItemCommand = new RelayCommand(ExecuteDeleteItem, CanOperateOnItem);
// [新增] 实例化可视化编辑器命令
        ZoomInCommand = new AsyncRelayCommand(async () => { if(_editorService != null) await _editorService.ExecuteAsync(DiagramCommand.ZoomIn()); });
        ZoomOutCommand = new AsyncRelayCommand(async () => { if(_editorService != null) await _editorService.ExecuteAsync(DiagramCommand.ZoomOut()); });
        UndoCommand = new AsyncRelayCommand(async () => { if(_editorService != null) await _editorService.ExecuteAsync(DiagramCommand.Undo()); });
        RedoCommand = new AsyncRelayCommand(async () => { if(_editorService != null) await _editorService.ExecuteAsync(DiagramCommand.Redo()); });
AddGraphNodeCommand = new AsyncRelayCommand(async () => { if(_editorService != null) await _editorService.ExecuteAsync(DiagramCommand.AddNode()); });
        AddJumpNodeCommand = new AsyncRelayCommand(async () => { if(_editorService != null) await _editorService.ExecuteAsync(DiagramCommand.AddJumpNode()); });
        RenameSelectedNodeCommand = new AsyncRelayCommand(async () => { if(_editorService != null) await _editorService.ExecuteAsync(DiagramCommand.RenameSelected()); });
        ToggleNodeTypeCommand = new AsyncRelayCommand(async () => { if(_editorService != null) await _editorService.ExecuteAsync(DiagramCommand.ToggleNodeType()); });
        DeleteSelectedNodeCommand = new AsyncRelayCommand(async () => { if(_editorService != null) await _editorService.ExecuteAsync(DiagramCommand.DeleteSelected()); });
        ValidateDiagramCommand = new AsyncRelayCommand(async () => { await ValidateDiagramAsync(true); }, CanOperateOnItem);
        ExportSvgCommand = new AsyncRelayCommand(async () => { if(_editorService != null) await _editorService.ExecuteAsync(DiagramCommand.ExportSvg()); });
        ExportPngCommand = new AsyncRelayCommand(async () => { if(_editorService != null) await _editorService.ExecuteAsync(DiagramCommand.ExportPng()); });
    }
    private async Task<bool> ValidateDiagramAsync(bool showSuccess = false)
    {
        if (_isValidatingDiagram)
        {
            SharedStatus = "编译检查正在进行，请稍后重试。";
            return false;
        }

        var editor = _editorService;
        var selectedItem = SelectedItem;
        var code = selectedItem?.MermainCode ?? string.Empty;
        if (editor == null || selectedItem == null)
        {
            SharedStatus = "无法编译检查：请先选择序列并等待图形编辑器加载完成。";
            SharedLogs.Add(SharedStatus);
            MessageBox.Show(SharedStatus, "编译检查", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }

        _isValidatingDiagram = true;
        _diagramSyncTimer.Stop();
        try
        {
            SharedStatus = "正在编译检查...";
            var result = await editor.ValidateAsync(code);
            if (!ReferenceEquals(SelectedItem, selectedItem) || (selectedItem.MermainCode ?? string.Empty) != code || !ReferenceEquals(_editorService, editor))
                result = new DiagramValidationResult(false, "检查期间序列、源码或编辑器已改变，请重新编译检查。");
            else
            {
                var missingPlcNodes = MermaidRelationsParser.FindMissingPlcNodes(code, PlcNodes);
                if (missingPlcNodes.Count > 0)
                {
                    var sb = new StringBuilder();
                    if (!result.Success && !string.IsNullOrWhiteSpace(result.Message))
                    {
                        sb.AppendLine(result.Message.TrimEnd());
                        sb.AppendLine();
                    }
                    else
                    {
                        sb.AppendLine("【编译检查失败】发现以下 PlcNodeTypeTable 校验问题：");
                        sb.AppendLine();
                    }

                    sb.AppendLine($"PlcNodeTypeTable 节点缺失（共 {missingPlcNodes.Count} 处）：");
                    for (int i = 0; i < missingPlcNodes.Count; i++)
                    {
                        var item = missingPlcNodes[i];
                        sb.AppendLine($"  {i + 1}. 节点 [{item.Label}] ({item.Id}) 未在 PlcNodeTypeTable 中定义");
                    }

                    result = new DiagramValidationResult(false, sb.ToString().TrimEnd());
                }
            }
            SharedStatus = result.Success ? "编译检查通过。" : "编译检查失败，已停止后续操作。";
            SharedLogs.Add(result.Message);
            if (!result.Success || showSuccess)
                MessageBox.Show(result.Message, "编译检查", MessageBoxButton.OK,
                    result.Success ? MessageBoxImage.Information : MessageBoxImage.Warning);
            return result.Success;
        }
        catch (Exception exception)
        {
            SharedStatus = $"编译检查失败: {exception.Message}";
            SharedLogs.Add(SharedStatus);
            MessageBox.Show(SharedStatus, "编译检查", MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
        finally
        {
            _isValidatingDiagram = false;
        }
    }
    private string NextPlcNodeId()
    {
        var usedIds = PlcNodes.Select(node => node.Id).ToHashSet(StringComparer.Ordinal);
        var nextId = 1;
        while (usedIds.Contains(nextId.ToString(System.Globalization.CultureInfo.InvariantCulture))) nextId++;
        return nextId.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    private void AddPlcNode()
    {
        var nodeType = Enum.TryParse<PlcNodeType>(SelectedPlcNodeTypeFilter, out var selectedType)
            ? selectedType : PlcNodeType.CallSequence;
        var node = new PlcNodeModel { Id = NextPlcNodeId(), NodeType = nodeType };
        PlcNodes.Add(node);
        SelectedPlcNode = node;
        SharedStatus = $"已添加 PLC 节点 {node.Id}";
    }

    private void DeletePlcNode()
    {
        if (SelectedPlcNode == null) return;
        var selectedIndex = FilteredPlcNodes.IndexOf(SelectedPlcNode);
        PlcNodes.Remove(SelectedPlcNode);
        SelectedPlcNode = FilteredPlcNodes.Count == 0 ? null :
            (PlcNodeModel)FilteredPlcNodes.GetItemAt(Math.Min(Math.Max(selectedIndex, 0), FilteredPlcNodes.Count - 1));
        SharedStatus = "已删除 PLC 节点";
    }

    private bool CanClearPlcNodes() => PlcNodes.Count > 0;

    private void ClearPlcNodes()
    {
        if (MessageBox.Show($"确认清空全部 {PlcNodes.Count} 个 PLC 节点？此操作不会修改 Mermaid 图形或关系表。",
            "清空 PLC 节点", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;

        SelectedPlcNode = null;
        PlcNodes.Clear();
        SharedStatus = "已清空 PLC 节点表";
        SharedLogs.Add(SharedStatus);
    }

    private async Task ImportPlcNodesAsync()
    {
        var dialog = new OpenFileDialog { Title = "导入 PLC 节点", Filter = "CSV Files (*.csv)|*.csv|All Files (*.*)|*.*" };
        if (dialog.ShowDialog() != true) return;
        var replaceExisting = true;
        if (PlcNodes.Count > 0)
        {
            var choice = MessageBox.Show("是否覆盖现有 PLC 节点？\n是：覆盖；否：追加；取消：放弃导入。", "导入 PLC 节点", MessageBoxButton.YesNoCancel);
            if (choice == MessageBoxResult.Cancel) return;
            replaceExisting = choice == MessageBoxResult.Yes;
        }
        var result = await _plcNodeCsvService.ImportAsync(dialog.FileName);
        if (!result.IsSuccess || result.Data == null)
        {
            SharedStatus = $"PLC 节点导入失败: {result.ErrorMessage}";
            SharedLogs.Add(SharedStatus);
            MessageBox.Show(SharedStatus, "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        if (replaceExisting)
        {
            SelectedPlcNode = null;
            PlcNodes.Clear();
        }
        foreach (var node in result.Data)
        {
            if (string.IsNullOrWhiteSpace(node.Id) || PlcNodes.Any(existing => existing.Id == node.Id))
                node.Id = NextPlcNodeId();
            PlcNodes.Add(node);
        }
        SelectedPlcNode = PlcNodes.FirstOrDefault();
        SharedStatus = $"已导入 {result.Data.Count} 个 PLC 节点";
        SharedLogs.Add(SharedStatus);
    }

    private async Task ImportOesPlcNodesAsync()
    {
        var dialog = new OpenFileDialog
        {
            Title = "导入 OES 配置",
            Filter = "OES XML 配置 (*.xml)|*.xml|所有文件 (*.*)|*.*"
        };
        if (dialog.ShowDialog() != true) return;

        try
        {
            var nodes = await Task.Run(() => _parserService.ParsePlcNodes(System.Xml.Linq.XDocument.Load(dialog.FileName)));
            if (nodes.Count == 0)
            {
                SharedStatus = "OES 配置中没有可导入的 Unit 或 Chain，现有表格保持不变。";
                SharedLogs.Add(SharedStatus);
                MessageBox.Show(SharedStatus, "导入 OES 配置", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var replaceExisting = true;
            if (PlcNodes.Count > 0)
            {
                var choice = MessageBox.Show($"已解析 {nodes.Count} 个 PLC 节点。是否覆盖现有表格？\n是：覆盖；否：追加；取消：放弃导入。",
                    "导入 OES 配置", MessageBoxButton.YesNoCancel, MessageBoxImage.Question, MessageBoxResult.Cancel);
                if (choice == MessageBoxResult.Cancel) return;
                replaceExisting = choice == MessageBoxResult.Yes;
            }

            if (replaceExisting)
            {
                SelectedPlcNode = null;
                PlcNodes.Clear();
            }
            foreach (var node in nodes)
            {
                node.Id = NextPlcNodeId();
                PlcNodes.Add(node);
            }
            SelectedPlcNode = nodes.First();
            SharedStatus = $"已从 OES 导入 {nodes.Count} 个节点：流程链 {nodes.Count(node => node.NodeType == PlcNodeType.CallSequence)}，" +
                $"单元 {nodes.Count(node => node.NodeType == PlcNodeType.CallUnit)}，动作 {nodes.Count(node => node.NodeType == PlcNodeType.Action)}。缺失信息可在表格中补全。";
            SharedLogs.Add(SharedStatus);
        }
        catch (Exception exception)
        {
            SharedStatus = $"OES 配置导入失败: {exception.Message}";
            SharedLogs.Add(SharedStatus);
            MessageBox.Show(SharedStatus, "导入 OES 配置", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async Task ExportPlcNodesAsync()
    {
        var dialog = new SaveFileDialog { Title = "导出 PLC 节点", Filter = "CSV Files (*.csv)|*.csv", FileName = "PlcNodes.csv" };
        if (dialog.ShowDialog() != true) return;
        var result = await _plcNodeCsvService.ExportAsync(dialog.FileName, PlcNodes.ToArray());
        SharedStatus = result.IsSuccess ? $"已导出 {PlcNodes.Count} 个 PLC 节点" : $"PLC 节点导出失败: {result.ErrorMessage}";
        SharedLogs.Add(SharedStatus);
        if (!result.IsSuccess) MessageBox.Show(SharedStatus, "Error", MessageBoxButton.OK, MessageBoxImage.Error);
    }

    private async Task SetExampleCodeAsync(string fileName)
    {
        var selectedItem = SelectedItem;
        if (selectedItem == null) return;
        if (!string.IsNullOrWhiteSpace(selectedItem.MermainCode) &&
            MessageBox.Show("加载示例将替换当前节点的 Mermaid 源码和关系表，是否继续？", "加载 Mermaid 示例",
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;

        try
        {
            var filePath = Path.Combine(AppContext.BaseDirectory, "Configs", fileName);
            var code = await File.ReadAllTextAsync(filePath);
            if (string.IsNullOrWhiteSpace(code)) throw new InvalidDataException($"示例文件内容为空: {filePath}");
            if (!ReferenceEquals(SelectedItem, selectedItem)) return;
            _tableGeneratedCode = null;
            selectedItem.MermainCode = code;
            _diagramSyncTimer.Stop();
            await SyncSelectedDiagramAsync(true);
            SharedStatus = $"已加载 Mermaid 示例: {fileName}";
            SharedLogs.Add(SharedStatus);
        }
        catch (Exception exception)
        {
            SharedStatus = $"加载 Mermaid 示例失败: {exception.Message}";
            SharedLogs.Add(SharedStatus);
            MessageBox.Show(SharedStatus, "加载 Mermaid 示例", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async Task SetExamplePlcNodesAsync()
    {
        if (PlcNodes.Count > 0 && MessageBox.Show("加载示例将替换当前 PLC 节点表，是否继续？",
            "加载示例", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;

        var filePath = Path.Combine(AppContext.BaseDirectory, "Configs", "PlcNodes_example3.csv");
        var result = await _plcNodeCsvService.ImportAsync(filePath);
        if (!result.IsSuccess || result.Data == null)
        {
            SharedStatus = $"加载 PLC 示例失败: {result.ErrorMessage}";
            SharedLogs.Add(SharedStatus);
            MessageBox.Show(SharedStatus, "加载示例", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        SelectedPlcNode = null;
        PlcNodes.Clear();
        foreach (var node in result.Data) PlcNodes.Add(node);
        SelectedPlcNode = PlcNodes.FirstOrDefault();
        SharedStatus = $"已加载 {PlcNodes.Count} 个 PLC 示例节点";
        SharedLogs.Add(SharedStatus);
    }

/// <summary>
    /// [新增] 供 View 层注入底层的 WebView2 编辑器服务
    /// </summary>
    public async Task InitializeEditorServiceAsync(IFlowchartEditor editorService)
    {
        if (_editorService != null)
            _editorService.MessageReceived -= OnEditorMessageReceived;
        _editorService = editorService;
        _editorService.MessageReceived += OnEditorMessageReceived;
        await _editorService.ExecuteAsync(new DiagramCommand("setViewOptions", new
        {
            placementMode = PlacementMode.ToLowerInvariant(),
            layoutMode = LayoutMode.ToLowerInvariant(),
            showGrid = ShowGrid,
            showNodeId = ShowNodeId,
            connectMode = IsConnectMode
        }));
        await SyncSelectedDiagramAsync();
        SharedStatus = "图形引擎已加载";
    }
/// <summary>
    /// [新增] 处理从 WebView2/前端 发回来的消息
    /// </summary>
    private void OnEditorMessageReceived(object? sender, DiagramMessageEventArgs e)
    {
        Application.Current.Dispatcher.BeginInvoke(new Action(() =>
        {
            switch (e.MessageType)
            {
                case "addNode":
                case "renameNode":
                    if (_isNodeDialogOpen) break;
                    _isNodeDialogOpen = true;
                    try
                    {
                        ShowNodeNameDialog(e);
                    }
                    catch (Exception exception)
                    {
                        Serilog.Log.Error(exception, "Failed to open or apply node dialog for {MessageType}", e.MessageType);
                        SharedLogs.Add($"[Node Dialog Error] {exception}");
                        SharedStatus = $"节点编辑失败：{exception.Message}";
                    }
                    finally
                    {
                        _isNodeDialogOpen = false;
                    }
                    break;
                case "codeUpdated":
                    var code = e.GetStringProperty("code");
                    if (SelectedItem != null && !string.IsNullOrEmpty(code))
                    {
                        _diagramSyncTimer.Stop();
                        _isSyncingFromDiagram = true;
                        try
                        {
                            SelectedItem.MermainCode = code;
                        }
                        catch (Exception ex)
                        {
                            SharedStatus = $"WebView2 codeUpdated failed: {ex.Message}";
                            SharedLogs.Add(SharedStatus);
                        }
                        finally
                        {
                            _isSyncingFromDiagram = false;
                        }
                        UpdateRelationsFromCode(code);
                    }
                    SharedStatus = "图形已更新并同步代码";
                    break;
                case "status":
                    SharedStatus = e.GetStringProperty("message") ?? "就绪";
                    break;
                case "error":
                    var msg = e.GetStringProperty("message");
                    SharedLogs.Add($"[Editor Error] {msg}");
                    SharedStatus = "编辑器报错";
                    break;
                case "exportResult":
                    var format = e.GetStringProperty("format");
                    var data = e.GetStringProperty("data");
                    if (!string.IsNullOrEmpty(format) && !string.IsNullOrEmpty(data))
                    {
                        SaveExportedData(format, data);
                    }
                    break;
            }
        }));
    }

    private void ShowNodeNameDialog(DiagramMessageEventArgs message)
    {
        if (SelectedItem == null || _editorService == null) return;
        var selectedSequence = SelectedItem;
        var originalLabel = message.GetStringProperty("label") ?? string.Empty;
        var nodeId = message.GetStringProperty("nodeId");
        var dialogViewModel = new NodeNameDialogViewModel(PlcNodes, originalLabel);
        var dialog = new AutoSfcGenerator.Views.NodeNameDialog(dialogViewModel)
        {
            Owner = Application.Current.MainWindow,
            Title = message.MessageType == "addNode" ? "添加节点" : "修改节点文字"
        };
        if (dialog.ShowDialog() != true || SelectedItem != selectedSequence) return;
        var command = message.MessageType == "addNode"
            ? DiagramCommand.AddNodeWithLabel(dialogViewModel.NodeLabel)
            : DiagramCommand.RenameNode(nodeId, originalLabel, dialogViewModel.NodeLabel);
        _ = _editorService.ExecuteAsync(command);
    }
// [新增] 保存前端传回的图片数据到本地文件
    private void SaveExportedData(string format, string data)
    {
        var isPng = format == "png";
        var dlg = new SaveFileDialog
        {
            Filter = isPng ? "PNG 图片|*.png" : "SVG 矢量图|*.svg",
            FileName = isPng ? "diagram.png" : "diagram.svg"
        };
        
        if (dlg.ShowDialog() == true)
        {
            try
            {
                if (isPng)
                {
                    // data URL 格式通常为: data:image/png;base64,xxxxxx...
                    var base64 = data[(data.IndexOf(',') + 1)..];
                    File.WriteAllBytes(dlg.FileName, Convert.FromBase64String(base64));
                }
                else
                {
                    File.WriteAllText(dlg.FileName, data);
                }
                SharedStatus = $"已导出: {dlg.FileName}";
                SharedLogs.Add($"[Export Success] 成功导出到 {dlg.FileName}");
            }
            catch (Exception ex)
            {
                MessageBox.Show($"导出失败: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }
    private void Help()
    {
        MessageBox.Show("OpCon Configuration Tool v1.0\n\n" +
                        "1. Use 'Import XML' to parse the original configuration file.\n" +
                        "2. Select nodes in the tree view and edit parameters.\n" +
                        "3. Use File -> Save to save the current work progress.\n" +
                        "4. Use File -> Open to restore previous work.", 
                        "Help");
    }
        private void ExecutePickOesXmlFile()
    {
        // Call the Service to get the path
        var path = PickOesXmlFile();
        if (path != null) OesFilePath = path;
    }
    private async Task ExecuteGenerateTree()
    {
        // Call the Service to get the path
        var path = PickOesXmlFile();
        if (path != null) OesFilePath = path;
        // Start parse
        IsBusy = true;
        TreeData.Clear();
        try
        {
            // 1. If there is a path, delegate to FileService to read
            if (!string.IsNullOrWhiteSpace(OesFilePath))
            {
                var content = await _oesFileService.ReadTextAsync(OesFilePath);
                if (content != null) OesXmlInput = content;
            }

            if (string.IsNullOrWhiteSpace(OesXmlInput))
            {
                MessageBox.Show("No input content.", "Warning");
                return;
            }

            // 2. Delegate to ParserService to parse
            var result = await Task.Run(() => _parserService.ParseConfig(OesXmlInput));
            foreach (var item in result) TreeData.Add(item);
        }
        catch (Exception ex)
        {
            TreeData.Add(new OpConItem { Name = $"Error: {ex.Message}" });
        }
        finally
        {
            IsBusy = false;
        }
        TreeFileFolder = OesFilePath;
    }


    // open file dialog for OES tree XML files
    public string PickOesXmlFile()
    {
        var dialog = new OpenFileDialog { Filter = "XML Files|*.xml|All|*.*", Title = "choose XML config file" };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }
    private async Task ExecuteSaveProject()
    {
        if (TreeData == null || TreeData.Count == 0)
        {
            MessageBox.Show("There is currently no modelTree data to save.", "Tip");
            return;
        }
        if (TreeFileFolder == null || TreeFileFolder == "")
        {
            MessageBox.Show("There is currently no XmlConfigPath data to save.", "Tip");
            return;
        }
        if (_selectedPlcOpenSequenceFolder != PlcOpenSequenceFolderType.NEXEED_TREE && ( _defaultTwincatFilePath == ""|| _defaultTwincatFilePath == null))
        {
            MessageBox.Show("_defaultTwincatFilePath not set", "Tip");
            return;
        }
        if (_selectedPlcOpenSequenceFolder == PlcOpenSequenceFolderType.NEXEED_TREE && ( TwincatFilePath == ""|| TwincatFilePath == null))
        {
            MessageBox.Show("_defaultTwincatFilePath not set", "Tip");
            return;
        }
        // Delegate to FileService to save
        if (_projectData == null)
        {
            _projectData = new ProjectShareDataModels();
        }
        // Delegate to FileService to save
        _projectData.OpConItems = TreeData;
        _projectData.OesXmlConfigPath = TreeFileFolder;

        _projectData.ExportXmlFilePath = ExportSfcXmlFilePath;
        _projectData.TwinCatFilePath = TwincatFilePath;
        _projectData.DefaultTwinCatFolderPath = DefaultTwincatFilePath;
        _projectData.TwinCatTypeSel = SelectedTwinCatType;
        _projectData.PlcOpenSequenceFolderSel = SelectedPlcOpenSequenceFolder;
        //await _oesFileService.SaveProjectAsync(_projectData);
        // 1. UI 职责：让用户选择路径
        var dialog = new SaveFileDialog
        {
            Title = "Save Project",
            Filter = "OpCon Project (*.json)|*.json",
            FileName = "ProjectData"
        };

        if (dialog.ShowDialog() == true)
        {
            try
            {
                // 2. 业务职责：调用底层服务干活
                _projectData.PlcNodes = new ObservableCollection<PlcNodeModel>(PlcNodes);
                await _oesFileService.SaveProjectAsync(_projectData, dialog.FileName);
                
                // 3. UI 职责：干活成功，通知用户
                MessageBox.Show("Save project success!", "Success");
            }
            catch (Exception ex)
            {
                // 3. UI 职责：干活失败，拦截异常并警告用户
                MessageBox.Show($"Save project failed: {ex.Message}", "Error");
            }
        }
    }
    private async Task ExecuteOpenProject()
    {
        // Delegate to FileService to open and get data
        //var result = await _oesFileService.OpenProjectAsync();
        // 假设这是你当前 ViewModel 里维护的项目数据属性
            ProjectShareDataModels result = null;
            string CurrentFilePath = string.Empty;
            var dialog = new OpenFileDialog
            {
                Title = "Open Project",
                Filter = "OpCon Project (*.json)|*.json"
            };

            if (dialog.ShowDialog() == true)
            {
                try
                {
                    string jsonString = await File.ReadAllTextAsync(dialog.FileName);
                    var projectData = JsonSerializer.Deserialize<ProjectShareDataModels>(jsonString);
                    CurrentFilePath = dialog.FileName;
                    if (projectData != null)
                    {
                        MessageBox.Show("File loaded successfully!", "Success");
                        result = projectData;
                        //return (projectData, dialog.FileName);
                    }
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"File loaded failed: {ex.Message}", "ERROR");
                }
            }

        if (result != null)
        {
            if (!TryCloseProject()) return;
            FilePath = CurrentFilePath;
            foreach (var item in result.OpConItems ?? new ObservableCollection<OpConItem>()) TreeData.Add(item);
            foreach (var node in result.PlcNodes ?? new ObservableCollection<PlcNodeModel>())
            {
                if (node != null) PlcNodes.Add(node);
            }
            SelectedPlcNode = PlcNodes.FirstOrDefault();
            TreeFileFolder                = result.OesXmlConfigPath;
            ExportSfcXmlFilePath          = result.ExportXmlFilePath;
            TwincatFilePath               = result.TwinCatFilePath;
            DefaultTwincatFilePath        = result.DefaultTwinCatFolderPath;
            SelectedTwinCatType           = result.TwinCatTypeSel;
            SelectedPlcOpenSequenceFolder = result.PlcOpenSequenceFolderSel;
        }
        else { return; }
        //save parameter to user setting
        UserSettingsDataModels tempUserSettings = new UserSettingsDataModels();
        tempUserSettings.OesXmlFilePath           = result.OesXmlConfigPath;
        tempUserSettings.ExportXmlFilePath        = result.ExportXmlFilePath;
        tempUserSettings.TwinCatFilePath           = result.TwinCatFilePath;
        tempUserSettings.DefaultTwinCatFolderPath  = result.DefaultTwinCatFolderPath;
        tempUserSettings.TwinCatTypeSel            = result.TwinCatTypeSel;
        tempUserSettings.PlcOpenSequenceFolderSel  = result.PlcOpenSequenceFolderSel;
        _userSettingsService.Save(tempUserSettings);

    }
    private void ExecuteCloseProject()
    {
        TryCloseProject();
    }

    private bool TryCloseProject()
    {
        if (TreeData.Count > 0 || PlcNodes.Count > 0)
        {
            if (MessageBox.Show("Are you sure you want to close? Unsaved data will be lost.", "Confirm", MessageBoxButton.YesNo) != MessageBoxResult.Yes)
                return false;
        }
        TreeData.Clear();
        SelectedItem = null;
        SelectedPlcNode = null;
        PlcNodes.Clear();
        _tableGeneratedCode = null;
        _projectData = null;
        TreeFileFolder = string.Empty;
        OesFilePath = string.Empty;
        OesXmlInput = string.Empty;
        FilePath = string.Empty;
        SequenceName = string.Empty;
        return true;
    }
    private bool CanGenerate() => !IsBusy;


   public async Task TableGenerateXml()
   {
       if (_isGeneratingXml || SelectedItem == null) return;
        if (OesXmlFilePath != TreeFileFolder)
        {
            if (MessageBox.Show("Setting parameter and saved parameter not the same,oes tree file", "Confirm", MessageBoxButton.YesNo) != MessageBoxResult.Yes)
                return;
        }
        if ((SequenceName == null) || (SequenceName == ""))
        {
            if (MessageBox.Show("Generate sfc name not define", "Confirm", MessageBoxButton.YesNo) != MessageBoxResult.Yes)
                return;
        }
        if (ExportSfcXmlFilePath == null || ExportSfcXmlFilePath == "" || !Directory.Exists(ExportSfcXmlFilePath))
        {
            MessageBox.Show("The current ExportSfcXmlFilePath path is not available, check the settings page", "Tip");
            return;
        }
       _isGeneratingXml = true;
       try
       {
           var sequenceName = SequenceName;
           var exportPath = ExportSfcXmlFilePath;
           var sequenceFolder = SequenceFolderPath;
           if (!await ValidateDiagramAsync()) return;
           if (SequenceName != sequenceName || ExportSfcXmlFilePath != exportPath || SequenceFolderPath != sequenceFolder)
           {
               SharedStatus = "检查期间生成参数已改变，请重新生成。";
               SharedLogs.Add(SharedStatus);
               return;
           }
           SharedStatus = "Generating Table XML...";
           SharedLogs.Add("--- Start Generating sfc.XML process---");
           string pousName = SequenceName + generateCount.ToString();
           string SfcXmlFilePath = ExportSfcXmlFilePath;
           List<PeripheralConfig> SpecPeripheralConfig = PlcNodes
               .Where(node => !string.IsNullOrWhiteSpace(node.Peripheral))
               .Select(node => new PeripheralConfig
               {
                   Peripheral = node.Peripheral,
                   Bmk = node.BMK ?? string.Empty,
                   Vendor = node.Vendor ?? string.Empty,
                   Type = node.Type ?? string.Empty
               })
               .ToList();
           SfcGenerateResult result = _tableGenerateService.SfcGenerate(pousName, SelectedItem.RelationData?.ToList(), SelectedItem.MermainCode, SpecPeripheralConfig, SfcXmlFilePath, sequenceFolder);
           SfcGeneratedFilePath = result.GeneratePath;
           SharedStatus = "Generation Complete.";
           generateCount = generateCount + 1;
           foreach (var log in result.DetailLogs)
           {
               SharedLogs.Add(log);
           }
           SharedStatus = result.SummaryMessage;
       }
        catch (Exception exception)
        {
            SharedStatus = $"TableGenerateXml faid: {exception.Message}";
            SharedLogs.Add(SharedStatus);
            MessageBox.Show(SharedStatus, "TableGenerateXml failed", MessageBoxButton.OK, MessageBoxImage.Error);
        }
       finally
       {
           //MessageBox.Show("TableGenerateXml failed", "Tip");
           _isGeneratingXml = false;
       }
    }

    //update actTwincatFilePath
    private string GetTwincatFilePath()
    { 

        if (_selectedPlcOpenSequenceFolder == PlcOpenSequenceFolderType.NEXEED_TREE)
        {
            return TwincatFilePath;
        }
        else
        {
            return(_defaultTwincatFilePath + "\\MyAutomatedSolution.sln");
        }
    }
   private async Task OpenTwincat()
   {
        _actTwincatFilePath = GetTwincatFilePath();
        if (_actTwincatFilePath == null || _actTwincatFilePath == "" || !File.Exists(_actTwincatFilePath))
        {
            MessageBox.Show("_actTwincatFilePath, check the settings page", "Tip");
            return;
        }
        var logs = await _mainService.OpenTwincat(_actTwincatFilePath,SelectedTwinCatType);
        if (logs != null)
        {
            foreach (var log in logs)
            {
                SharedLogs.Add(log);
            }
        }
    }
   private async Task ImportTwincat()
   {
        _actTwincatFilePath = GetTwincatFilePath();
        if (_actTwincatFilePath == null || _actTwincatFilePath == "" || !File.Exists(_actTwincatFilePath))
        {
            MessageBox.Show("_actTwincatFilePath, check the settings page", "Tip");
            return;
        }
        var logs = await _mainService.ImportTwincat(SfcGeneratedFilePath,_actTwincatFilePath,SelectedTwinCatType,SequenceFolderPath);
        if (logs != null)
        {
            foreach (var log in logs)
            {
                SharedLogs.Add(log);
            }
        }
    }
    private bool CanOperateOnItem() => SelectedItem != null;
    public void OnNavigatedTo(object parameter)
    {
        LoadUserSettings();
    }
    private void LoadUserSettings()
    {
        var userSettings = _userSettingsService.Load();
        OesXmlFilePath = userSettings.OesXmlFilePath;
        ExportSfcXmlFilePath = userSettings.ExportXmlFilePath;
        TwincatFilePath = userSettings.TwinCatFilePath;
        DefaultTwincatFilePath = userSettings.DefaultTwinCatFolderPath;
        SelectedTwinCatType = userSettings.TwinCatTypeSel;
        SelectedPlcOpenSequenceFolder = userSettings.PlcOpenSequenceFolderSel;
}

    public void OnNavigatedFrom()
    {
    }// --- Tree structure management logic (New) ---

    private void ExecuteAddUnit()
    {
        if (string.IsNullOrWhiteSpace(NewItemName))
        {
            MessageBox.Show("Please enter a folder name (Unit Name).", "Tip");
            return;
        }

        var newUnit = new OpConItem { Name = NewItemName, Type = ItemType.Unit };

        // 1. If no item is selected, add to the root
        if (SelectedItem == null)
        {
            TreeData.Add(newUnit);
        }
        // 2. If a Unit is selected, add under that Unit
        else if (SelectedItem.Type == ItemType.Unit)
        {
            SelectedItem.Children.Add(newUnit);
            // Automatically expand the parent node (better if the UI is bound to an IsExpanded property, simplified here)
        }
        // 3. If a Sequence (Chain) is selected, do not allow adding a child Unit (usual logic)
        else
        {
            MessageBox.Show("Cannot add a folder under a Sequence. Please select a Unit or no item.", "Invalid Operation");
        }
        
        // Clear the input box
        NewItemName = string.Empty;
    }

    private void ExecuteAddSequence()
    {
        if (string.IsNullOrWhiteSpace(NewItemName))
        {
            MessageBox.Show("Please enter a Sequence name.", "Tip");
            return;
        }

        if (SelectedItem == null || SelectedItem.Type != ItemType.Unit)
        {
            MessageBox.Show("Please select a Unit (folder) first, then add a Sequence here.", "Invalid Operation");
            return;
        }

        var newSeq = new OpConItem { Name = NewItemName, Type = ItemType.Chain };

        // ---------------------------------------------------------
        // Core optimization: Ensure Sequence is inserted before Folder (Unit)
        // ---------------------------------------------------------
        
        // 1. Find the first node of type Unit among the current children
        var firstUnit = SelectedItem.Children.FirstOrDefault(c => c.Type == ItemType.Unit);

        if (firstUnit != null)
        {
            // 2. If a Unit exists, get its index and insert the Sequence before it
            var index = SelectedItem.Children.IndexOf(firstUnit);
            SelectedItem.Children.Insert(index, newSeq);
        }
        else
        {
            // 3. If no Unit exists (the list is all Sequences or empty), just append to the end
            SelectedItem.Children.Add(newSeq);
        }

        NewItemName = string.Empty;
    }

    private void ExecuteDeleteItem()
    {
        if (SelectedItem == null) return;

        var result = MessageBox.Show($"Are you sure you want to delete '{SelectedItem.Name}'?\nAnd all its child nodes.", "Confirm Deletion", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (result != MessageBoxResult.Yes) return;

        OpConItem itemToDelete = SelectedItem;

        // 1. Try to delete from the root collection
        if (TreeData.Contains(itemToDelete))
        {
            TreeData.Remove(itemToDelete);
            SelectedItem = null;
            return;
        }

        // 2. Recursively find the parent node and delete
        // We traverse the entire TreeData to find the parent of itemToDelete
        foreach (var rootNode in TreeData)
        {
            if (RemoveChildRecursively(rootNode, itemToDelete))
            {
                SelectedItem = null;
                return;
            }
        }
    }

    // Recursive delete helper method
    private bool RemoveChildRecursively(OpConItem parent, OpConItem target)
    {
        if (parent.Children.Contains(target))
        {
            parent.Children.Remove(target);
            return true; // Deletion successful
        }

        foreach (var child in parent.Children)
        {
            if (RemoveChildRecursively(child, target))
                return true; // Deleted in a deeper child node
        }

        return false; // Not found
    }
        /// <summary>
        /// Parses the comment string to extract variables from different parts.
        /// </summary>
        private (string Variable1, string Variable2) ParseNode(string node)
        {
            if (string.IsNullOrEmpty(node))
                return ("", "");

            int startIdx = node.IndexOf('[') + 1;
            int endIdx = node.IndexOf(']');

            if (startIdx <= 0 || endIdx <= startIdx)
                return (node, "");

            // Use SafeSubstring to prevent index out of bounds
            return (

                SafeSubstring(node, 0, startIdx - 1),
                SafeSubstring(node,startIdx, endIdx - startIdx)
            );
        }
        /// <summary>
        /// Safe Substring method that returns an empty string or the remaining part if the length is insufficient, without throwing an exception.
        /// </summary>
        private string SafeSubstring(string input, int startIndex, int length)
        {
            if (string.IsNullOrEmpty(input) || startIndex >= input.Length)
                return string.Empty;

            if (startIndex + length > input.Length)
                return input.Substring(startIndex);

            return input.Substring(startIndex, length);
        }
}
