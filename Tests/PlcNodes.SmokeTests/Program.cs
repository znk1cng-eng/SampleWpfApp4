using AutoSfcGenerator.Core.Models;
using AutoSfcGenerator.Generator.Helpers;
using AutoSfcGenerator.Generator.Models;
using AutoSfcGenerator.Generator.Services;
using AutoSfcGenerator.Models;
using AutoSfcGenerator.Services;
using System.Text;

static void Check(bool condition, string description)
{
    if (!condition) throw new InvalidOperationException(description);
    Console.WriteLine($"PASS: {description}");
}

if (args.Contains("--jump-only"))
{
    RunJumpTerminalTests(Check);
    Console.WriteLine("All focused jump terminal checks passed.");
    return;
}

if (args.Contains("--select-variable-only"))
{
    Check((int)PlcNodeType.Delay == 6 && (int)PlcNodeType.SelectVariable == 7,
        "SelectVariable preserves existing persisted enum values");
    Check(PlcNodeModel.AvailableTypes.Contains(PlcNodeType.SelectVariable),
        "SelectVariable is available to type selectors and filters");
    var variableNode = new PlcNodeModel("8", PlcNodeType.SelectVariable, "Station.SelectedVariable", comment: "Variable selection");
    variableNode.BMK = "Device";
    variableNode.CommandIdx = 3;
    Check(variableNode.Name == "Station.SelectedVariable" && !variableNode.CanSelectPeripheral,
        "SelectVariable keeps its explicit name and disables peripheral selection");
    variableNode.Name = "Station.SelectedVariable_2";
    Check(variableNode.Name == "Station.SelectedVariable_2" && variableNode.BMK == "Device" && variableNode.CommandIdx == 3,
        "Editing a variable name does not apply Action name parsing");
    var variableCsvService = new PlcNodeCsvService();
    var variableCsv = variableCsvService.ExportToCsvString(new[] { variableNode });
    Check(variableCsv.Success && variableCsv.Data!.Contains("SelectVariable"),
        "CSV exports the SelectVariable type name");
    var restoredCsv = variableCsvService.ImportFromCsvString(variableCsv.Data!);
    Check(restoredCsv.Success && restoredCsv.Data!.Single() is
        { NodeType: PlcNodeType.SelectVariable, Name: "Station.SelectedVariable_2", BMK: "Device", CommandIdx: 3, Comment: "Variable selection" },
        "SelectVariable CSV round trip preserves node fields");
    var lowerCaseCsv = variableCsvService.ImportFromCsvString(variableCsv.Data!.Replace("SelectVariable", "selectvariable"));
    Check(lowerCaseCsv.Success && lowerCaseCsv.Data!.Single().NodeType == PlcNodeType.SelectVariable,
        "CSV accepts SelectVariable without case sensitivity");
    var variableProject = new ProjectShareDataModels { PlcNodes = new() { variableNode } };
    var variableJson = System.Text.Json.JsonSerializer.Serialize(variableProject);
    var restoredProject = System.Text.Json.JsonSerializer.Deserialize<ProjectShareDataModels>(variableJson);
    Check(restoredProject!.PlcNodes.Single() is { NodeType: PlcNodeType.SelectVariable, Name: "Station.SelectedVariable_2" },
        "Project JSON round trip preserves SelectVariable");
    var variableDialog = new AutoSfcGenerator.ViewModels.NodeNameDialogViewModel(new[] { variableNode }, variableNode.Name);
    Check(variableDialog.PlcNodeGroups.Single().Key == PlcNodeType.SelectVariable && variableDialog.CommentPreview.Contains(variableNode.Comment),
        "Node dialog groups SelectVariable and displays its comment");
    var switchedNode = new PlcNodeModel("9", PlcNodeType.Action)
    {
        Peripheral = "Peripheral", Vendor = "Vendor", Type = "Type"
    };
    switchedNode.NodeType = PlcNodeType.SelectVariable;
    switchedNode.Name = "Station.Variable";
    Check(!switchedNode.CanSelectPeripheral && switchedNode.Peripheral == "" && switchedNode.Vendor == "" && switchedNode.Type == "" &&
        switchedNode.Name == "Station.Variable",
        "Switching Action to SelectVariable clears peripheral fields and permits a custom name");
    Console.WriteLine("All focused SelectVariable checks passed.");
    return;
}

if (args.Contains("--node-dialog-only"))
{
    var dialogNodes = PlcNodeModel.AvailableTypes.Reverse()
        .SelectMany(nodeType => new[]
        {
            new PlcNodeModel("1", nodeType, $"{nodeType}_First", comment: "First comment"),
            new PlcNodeModel("2", nodeType, $"{nodeType}_Second", comment: "Second comment")
        }).ToArray();
    var groupedDialogModel = new AutoSfcGenerator.ViewModels.NodeNameDialogViewModel(dialogNodes, "Original");
    Check(groupedDialogModel.NodeLabel == "Original", "Node dialog preserves the initial label");
    Check(groupedDialogModel.PlcNodeGroups.Select(group => group.Key).SequenceEqual(PlcNodeModel.AvailableTypes),
        "Node dialog groups all NodeTypes in enum order");
    Check(groupedDialogModel.PlcNodeGroups.All(group => group.Count() == 2 && group.All(node => node.NodeType == group.Key)),
        "Every node is shown only within its NodeType group");
    Check(groupedDialogModel.PlcNodeGroups.SelectMany(group => group).All(node => dialogNodes.Contains(node)),
        "Node groups preserve the original nodes");
    groupedDialogModel.NodeLabel = dialogNodes[0].Name;
    Check(groupedDialogModel.CommentPreview.Contains("First comment"), "Choosing a grouped node preserves its comment preview");
    groupedDialogModel.NodeLabel = "Custom node";
    Check(groupedDialogModel.ConfirmCommand.CanExecute(null) && groupedDialogModel.CommentPreview == "",
        "Node dialog still accepts custom names");
    groupedDialogModel.NodeLabel = " ";
    Check(!groupedDialogModel.ConfirmCommand.CanExecute(null), "Node dialog rejects blank names");
    var emptyDialog = new AutoSfcGenerator.ViewModels.NodeNameDialogViewModel(Array.Empty<PlcNodeModel>(), "Custom");
    Check(emptyDialog.PlcNodeGroups.Count == 0 && emptyDialog.ConfirmCommand.CanExecute(null),
        "An empty PLC catalog still supports manual naming");
    Console.WriteLine("All focused node dialog checks passed.");
    return;
}

var service = new PlcNodeCsvService();
var oesParser = new OesXmlParserService();
var oesXml = @"<OpConHMI><Global><ObjectTypes><ObjectType name='Ignored'/></ObjectTypes></Global><Units>
    <Unit name='Station'><ChainAnalysis><ModeChains><ModeChain chainName='SqM_Station_Auto' id='1' name='Auto'/></ModeChains></ChainAnalysis>
        <Units><Unit name='Dispensing'><ChainAnalysis><CommandChains><CommandChain chainName='SqC_Dispensing_Process' id='1' name='Process'/></CommandChains><SubChains><SubChain chainName='SqS_Dispensing_Run' id='2' name='Run'/></SubChains></ChainAnalysis>
            <Units><Unit name='DispensPortal'><Views><View name='Ignored'/></Views><ManualFunctions><ManualFunction name='Ignored'/></ManualFunctions>
                <ChainAnalysis><CommandChains><CommandChain id='2' name='HomePositioning'/><CommandChain id='0' name='Activate'/><CommandChain id='0' name='Deactivate'/><CommandChain name='Incomplete'/></CommandChains></ChainAnalysis>
            </Unit><Unit name='DispensHeadAxis'><ChainAnalysis><CommandChains><CommandChain id='3' name='Homing'/></CommandChains></ChainAnalysis></Unit>
            <Unit name='Device_One'><Units/></Unit><Unit/></Units>
        </Unit></Units>
    </Unit></Units></OpConHMI>";
var oesNodes = oesParser.ParsePlcNodes(oesXml);
Check(oesNodes.Count == 10 && oesNodes.Count(node => node.NodeType == PlcNodeType.CallSequence) == 1 &&
    oesNodes.Count(node => node.NodeType == PlcNodeType.CallUnit) == 2 && oesNodes.Count(node => node.NodeType == PlcNodeType.Action) == 7,
    "OES includes sequence-owning branch Units, retained sequences and leaf commands");
Check(oesNodes.Any(node => node.Name == "Dispensing.SqS_Dispensing_Run" && node.Comment == "Run") &&
    !oesNodes.Any(node => node.Name.StartsWith("SqM", StringComparison.OrdinalIgnoreCase) ||
        node.Name.StartsWith("SqC", StringComparison.OrdinalIgnoreCase)),
    "OES prefixes SqS with its direct owning Unit and excludes SqM and SqC sequences");
Check(oesNodes.Any(node => node.Name == "DispensPortal_2" && node.BMK == "DispensPortal" && node.CommandIdx == 2 && node.Comment == "HomePositioning"),
        "OES leaf command maps owning Unit and command id to Action");
Check(oesNodes.Count(node => node.Name == "DispensPortal_0") == 2, "OES preserves distinct commands sharing the same id");
Check(oesNodes.Any(node => node.Name == "Device_One" && node.CommandIdx == null) &&
        oesNodes.Any(node => node.Name == "" && node.CommandIdx == null), "OES retains empty Units and missing fields without inventing command ids");
Check(oesNodes.Select(node => node.Id).Distinct().Count() == oesNodes.Count, "OES table ids are unique despite repeated local command ids");
Check(oesParser.ParsePlcNodes(oesXml.Replace("<OpConHMI>", "<OpConHMI xmlns='urn:oes'>")).Count == oesNodes.Count,
        "OES import supports a default XML namespace");
Check(oesParser.ParseConfig(oesXml).First().Children.First().Name == "SqM_Station_Auto", "Existing OES source tree parsing remains unchanged");
var oesRejected = false;
try { oesParser.ParsePlcNodes("<Other/>"); }
catch (FormatException) { oesRejected = true; }
Check(oesRejected, "Unrecognized XML fails rather than silently producing an empty import");
var incompleteAction = new PlcNodeModel { NodeType = PlcNodeType.Action, BMK = "Device_One", CommandIdx = null };
var incompleteJson = System.Text.Json.JsonSerializer.Serialize(incompleteAction);
Check(System.Text.Json.JsonSerializer.Deserialize<PlcNodeModel>(incompleteJson) is { Name: "Device_One", CommandIdx: null },
        "Incomplete Action survives project JSON without truncating underscore names");
var incompleteCsv = service.ImportFromCsvString(service.ExportToCsvString(new[] { incompleteAction }).Data!);
Check(incompleteCsv.Success && incompleteCsv.Data![0].Name == "Device_One" && incompleteCsv.Data[0].CommandIdx == null,
        "Incomplete Action survives CSV with a blank command index");
incompleteAction.CommandIdx = 4;
Check(incompleteAction.Name == "Device_One_4", "Completing an imported Action command index updates its name");
var namedAction = new PlcNodeModel { NodeType = PlcNodeType.Action, Name = "Custom_Action", CommandIdx = null };
Check(namedAction.Name == "Custom_Action" && namedAction.BMK == "", "An Action name without a numeric suffix does not invent a BMK");
Check(service.ImportFromCsvString(service.ExportToCsvString(new[] { namedAction }).Data!).Data![0].Name == "Custom_Action",
    "An Action with no BMK preserves its source name through CSV");
var malformedRejected = false;
try { oesParser.ParsePlcNodes("<OpConHMI><Units>"); }
catch (System.Xml.XmlException) { malformedRejected = true; }
Check(malformedRejected && oesParser.ParsePlcNodes("<OpConHMI><Units/></OpConHMI>").Count == 0,
    "Malformed OES XML fails and an empty Units container produces no rows");
var mixedNodes = oesParser.ParsePlcNodes(@"<OpConHMI><Units><Unit name='Mixed'><ChainAnalysis><CommandChains>
    <CommandChain chainName='SqS_Mixed_Run' id='1' name='Run'/><CommandChain id='2' name='Reset'/>
    </CommandChains></ChainAnalysis></Unit></Units></OpConHMI>");
Check(mixedNodes.Count == 2 && mixedNodes.Any(node => node.Name == "Mixed.SqS_Mixed_Run" && node.NodeType == PlcNodeType.CallSequence) &&
    mixedNodes.Any(node => node.Name == "Mixed_2" && node.NodeType == PlcNodeType.Action),
    "A leaf Unit can contain both sequence chains and direct Action commands");
Check(oesParser.ParsePlcNodes(@"<OpConHMI><Units><Unit name='Filtered'><ChainAnalysis><CommandChains>
    <CommandChain chainName='sqc_Filtered_Run'/><CommandChain chainName='SQC_Filtered_Reset'/>
    </CommandChains></ChainAnalysis></Unit></Units></OpConHMI>").Count == 0,
    "SqC filtering ignores case and never turns a filtered chain-only Unit into a fallback Action");
var scopedChains = oesParser.ParsePlcNodes(@"<OpConHMI><Units><Unit name='Parent'><Units>
    <Unit name='First'><ChainAnalysis><SubChains><SubChain chainName='sqs_Run'/></SubChains></ChainAnalysis></Unit>
    <Unit name='Second'><ChainAnalysis><SubChains><SubChain chainName='sqs_Run'/></SubChains></ChainAnalysis></Unit>
    </Units></Unit></Units></OpConHMI>");
Check(scopedChains.Count == 2 && scopedChains[0].Name == "First.sqs_Run" && scopedChains[1].Name == "Second.sqs_Run",
    "SqS prefix uses the immediate Unit, ignores case and distinguishes identically named chains");
var branchUnitNodes = oesParser.ParsePlcNodes(@"<OpConHMI><Units><Unit name='Station'>
    <ChainAnalysis><SubChains><SubChain chainName='SqS_Station_TryoutModeProcess'/></SubChains>
        <ModeChains><ModeChain chainName='SqM_Station_Auto'/></ModeChains></ChainAnalysis>
    <Units><Unit name='Dispensing'><ChainAnalysis>
        <CommandChains><CommandChain chainName='SqC_Dispensing_Process'/></CommandChains>
        <SubChains><SubChain chainName='SqS_Dispensing_Run'/></SubChains></ChainAnalysis>
        <Units><Unit name='DispensPortal'><ChainAnalysis><CommandChains>
            <CommandChain id='2' name='HomePositioning'/></CommandChains></ChainAnalysis></Unit>
        <Unit name='DispensHead'><ChainAnalysis>
            <CommandChains><CommandChain chainName='SqC_DispensHead_Homing'/></CommandChains>
            <SubChains><SubChain chainName='SqS_DispensHead_Fill'/></SubChains></ChainAnalysis>
            <Units><Unit name='DispensHeadAxis'><ChainAnalysis><CommandChains>
                <CommandChain id='3' name='Homing'/></CommandChains></ChainAnalysis></Unit></Units>
        </Unit></Units>
    </Unit></Units></Unit></Units></OpConHMI>");
var importedCallUnits = branchUnitNodes.Where(node => node.NodeType == PlcNodeType.CallUnit).ToArray();
Check(importedCallUnits.Select(node => node.Name).SequenceEqual(new[] { "Station", "Dispensing", "DispensHead" }),
    "OES sample imports each sequence-owning branch Unit exactly once, including Station");
Check(importedCallUnits.All(node => node.BMK == node.Name && node.CommandIdx == null),
    "Imported CallUnits retain Unit names and BMK without inventing command indices");
Check(branchUnitNodes.Count(node => node.NodeType == PlcNodeType.CallSequence) == 3 &&
    branchUnitNodes.Count(node => node.NodeType == PlcNodeType.Action) == 2,
    "Adding CallUnits preserves SqS sequences and leaf actions");
var filteredBranchNodes = oesParser.ParsePlcNodes(@"<Units><Unit name='Container'><Units>
    <Unit name='CommandOwner'><ChainAnalysis><CommandChains>
        <CommandChain chainName='sqc_CommandOwner_Run'/></CommandChains></ChainAnalysis>
        <Units><Unit name='Device'/></Units></Unit></Units></Unit></Units>");
Check(filteredBranchNodes.Count == 2 && filteredBranchNodes[0].NodeType == PlcNodeType.CallUnit &&
    filteredBranchNodes[0].Name == "CommandOwner" && filteredBranchNodes[1].NodeType == PlcNodeType.Action,
    "SqC-only branch Units remain callable while sequence-free containers and leaf Units are not CallUnits");
foreach (var initialLabel in new[] { string.Empty, "Existing node" })
{
    var importedDialogModel = new AutoSfcGenerator.ViewModels.NodeNameDialogViewModel(branchUnitNodes, initialLabel);
    Check(importedDialogModel.PlcNodeGroups.Single(group => group.Key == PlcNodeType.CallUnit)
        .Select(node => node.Name).SequenceEqual(new[] { "Station", "Dispensing", "DispensHead" }) &&
        importedDialogModel.NodeLabel == initialLabel,
        $"Node dialog exposes imported CallUnits for {(initialLabel.Length == 0 ? "adding" : "renaming")} nodes");
    importedDialogModel.NodeLabel = "DispensHead";
    Check(importedDialogModel.ConfirmCommand.CanExecute(null), "Imported CallUnit names can be confirmed in the node dialog");
}
if (args.Contains("--oes-only"))
{
    Console.WriteLine("All focused OES import checks passed.");
    return;
}
var listModel = new AutoSfcGenerator.ViewModels.ConfigEditorViewModel(new PeripheralCatalogService());
Check(listModel.ConfigRows.Count == 0, "Peripheral list waits for GetConfigurations");
listModel.GetConfigurations.Execute(null);
var listedCount = listModel.ConfigRows.Count;
var stubCatalog = new ListCatalogStub();
var stubList = new AutoSfcGenerator.ViewModels.ConfigEditorViewModel(stubCatalog);
stubList.GetConfigurations.Execute(null);
Check(stubList.ConfigRows.Count == 2 && stubList.ConfigRows[0].Vendor == "" && stubList.ConfigRows[1].Type == "",
    "Peripheral list preserves branches with no vendors or types");
stubCatalog.Fail = true;
stubList.GetConfigurations.Execute(null);
Check(stubList.ConfigRows.Count == 2 && stubList.StatusText.Contains("test failure"), "Catalog failure retains rows and displays error");
Check(listedCount > 0 && listModel.ConfigRows.All(row => row.Bmk == ""), "GetConfigurations populates read-only catalog without BMK input");
listModel.GetConfigurations.Execute(null);
Check(listModel.ConfigRows.Count == listedCount, "Repeated catalog loads replace rather than duplicate rows");
var realCatalog = new PeripheralCatalogService().Load(Path.Combine(AppContext.BaseDirectory, "Configs", "PeripheralsData.json"));
Check(realCatalog.Success && realCatalog.Items.Count > 0, "Real PeripheralsData.json loads using Core models");
Check(listedCount == realCatalog.Items.Sum(peripheral => peripheral.Vendors.Count == 0 ? 1 : peripheral.Vendors.Sum(vendor => Math.Max(1, vendor.Types.Count))),
    "Peripheral list includes every JSON vendor and type path");
var realNode = new PlcNodeModel("catalog", PlcNodeType.Action);
realNode.SetPeripheralCatalog(realCatalog.Items);
Check(realCatalog.Items.All(peripheral => realNode.PeripheralOptions.Contains(peripheral.Name)), "All JSON peripheral names appear in dropdown options");
foreach (var peripheral in realCatalog.Items)
{
    realNode.Peripheral = peripheral.Name;
    foreach (var vendor in peripheral.Vendors)
    {
        if (!realNode.VendorOptions.Contains(vendor.Name)) throw new InvalidOperationException("Missing vendor option");
        realNode.Vendor = vendor.Name;
        if (!vendor.Types.All(type => realNode.TypeOptions.Contains(type.Name))) throw new InvalidOperationException("Missing type option");
    }
}
Check(true, "All JSON Vendor and Type paths populate cascading dropdowns");
var catalog = new[]
{
    new PeripheralDefinition
    {
        Name = "Cylinder",
        Vendors = new List<PeripheralVendorDefinition>
        {
            new() { Name = "VendorA", Types = new List<PeripheralTypeDefinition> { new() { Name = "TypeA" } } },
            new() { Name = "VendorB", Types = new List<PeripheralTypeDefinition> { new() { Name = "TypeB" } } }
        }
    }
};
var action = new PlcNodeModel("1", PlcNodeType.Action, bmk: "Device_One", commandIdx: 3, comment: "中文,\"quoted\"\r\nsecond line");
action.SetPeripheralCatalog(catalog);
action.Peripheral = "Cylinder";
action.Vendor = "VendorA";
action.Type = "TypeA";
Check(action.Name == "Device_One_3", "Action name derives from BMK and CommandIdx");
Check(action.VendorOptions.Contains("VendorB") && action.TypeOptions.Contains("TypeA"), "Peripheral cascading options");
var path = Path.Combine(Path.GetTempPath(), $"plc-nodes-{Guid.NewGuid():N}.csv");
try
{
    var exported = await service.ExportAsync(path, new[] { action, new PlcNodeModel("2", PlcNodeType.Delay, name: "Delay_100ms") });
    Check(exported.IsSuccess, "Async CSV export");
    Check((await File.ReadAllBytesAsync(path)).Take(3).SequenceEqual(new byte[] { 0xEF, 0xBB, 0xBF }), "UTF-8 BOM for Excel");
    var imported = await service.ImportAsync(path);
    Check(imported.IsSuccess && imported.Data?.Count == 2, "Async CSV import");
    var restored = imported.Data![0];
    Check(restored.Comment == action.Comment && restored.Name == action.Name && restored.BMK == action.BMK && restored.CommandIdx == 3, "Unicode, commas, quotes and multiline comments round trip");
    Check(restored.Peripheral == action.Peripheral && restored.Vendor == action.Vendor && restored.Type == action.Type, "Peripheral fields round trip");
    Check(imported.Data[1].NodeType == PlcNodeType.Delay && imported.Data[1].Name == "Delay_100ms", "Non-Action name round trip");
    Check(!(await service.ImportAsync(path + ".missing")).IsSuccess, "Missing file returns failure");
    var cancelled = false;
    try { await service.ImportAsync(path, new CancellationToken(true)); }
    catch (OperationCanceledException) { cancelled = true; }
    Check(cancelled, "Import cancellation propagates");
}
finally
{
    File.Delete(path);
}

var legacy = service.ImportFromCsvString("Name,Type\nSeq_Init,Sequence\nUnit_Check,Transition\n");
Check(legacy.Success && legacy.Data![0].NodeType == PlcNodeType.CallSequence && legacy.Data[1].NodeType == PlcNodeType.CallUnit, "Legacy Type and aliases");
Check(legacy.Data![0].BMK == "" && legacy.Data[0].CommandIdx == 0, "Missing headers do not read unrelated fields");
var recovered = service.ImportFromCsvString("Node_Type,Name\nAction,Motor_Unit_7\n");
Check(recovered.Success && recovered.Data![0].BMK == "Motor_Unit" && recovered.Data[0].CommandIdx == 7, "Action name recovery and normalized header");
var explicitAction = service.ImportFromCsvString("NodeType,Name,BMK,CommandIdx\nAction,Old_9,New,2\n");
Check(explicitAction.Success && explicitAction.Data![0].Name == "New_2", "Explicit Action fields take precedence over Name");
Check(!service.ImportFromCsvString("Id,NodeType\n1,Unknown\n").Success, "Invalid node type rejected");
Check(!service.ImportFromCsvString("NodeType,CommandIdx\nAction,abc\n").Success, "Invalid command index rejected");
Check(!service.ImportFromCsvString("Id,Name\n1,\"unfinished").Success, "Unterminated quotes rejected");
Check(service.ImportFromCsvString("Id,NodeType\n,,\n").Data!.Count == 0, "Empty records ignored");
action.Vendor = "VendorB";
Check(action.Type == "" && action.TypeOptions.Contains("TypeB"), "Vendor changes reset Type");
action.NodeType = PlcNodeType.Delay;
Check(!action.CanSelectPeripheral && action.Peripheral == "" && action.Vendor == "" && action.Type == "", "Non-Action nodes clear peripheral fields");
Console.WriteLine("All PLC node smoke checks passed.");
var dialogModel = new AutoSfcGenerator.ViewModels.NodeNameDialogViewModel(new[]
{
    new PlcNodeModel("1", PlcNodeType.CallSequence, name: "Seq_Init", comment: "Initialize station"),
    new PlcNodeModel("2", PlcNodeType.Delay, name: "Delay_100ms")
}, "Seq_Init");
Check(dialogModel.NodeLabel == "Seq_Init" && dialogModel.CommentPreview.Contains("Initialize station"), "Dialog preselection shows matching comment");
dialogModel.NodeLabel = "delay_100ms";
Check(dialogModel.CommentPreview == "备注：无", "Dialog matching is case insensitive and handles empty comments");
dialogModel.NodeLabel = "Custom node";
Check(dialogModel.CommentPreview == "" && dialogModel.ConfirmCommand.CanExecute(null), "Dialog accepts custom nonempty names");
dialogModel.NodeLabel = " ";
Check(!dialogModel.ConfirmCommand.CanExecute(null), "Dialog rejects empty names");
bool? closeResult = null;
dialogModel.CloseRequested += (sender, confirmed) => closeResult = confirmed;
dialogModel.CancelCommand.Execute(null);
Check(closeResult == false, "Dialog cancellation result");
dialogModel.NodeLabel = "Seq_Init";
dialogModel.ConfirmCommand.Execute(null);
Check(closeResult == true, "Dialog confirmation result");
var relations = MermaidRelationsParser.GenerateSummaryResult("graph TD\n A[Seq_Init] --> B[Delay_100ms]\n");
Check(relations.Rows.Count == 2 && relations.Rows[1].ObjectNameActionIoName == "Delay_100ms" && relations.Rows[1].RelationName == "Seq_Init", "Mermaid source produces matching relationship rows");
Check(MermaidRelationsParser.GenerateSummaryResult("graph TD\n").Rows.Count == 0, "Empty source clears relationship rows");
Console.WriteLine("All dialog and relationship checks passed.");
var disconnected = MermaidRelationsParser.GenerateSummaryResult("graph TD\n A[Seq_Init] --> B[Delay_100ms]\n C[New_Node]\n");
Check(disconnected.Rows.Count == 3 && disconnected.Rows.Any(row => row.ObjectNameActionIoName == "New_Node" && row.Relations == 0), "New unconnected nodes appear in relation rows");
var example = await service.ImportAsync(Path.Combine(AppContext.BaseDirectory, "Configs", "PlcNodes_example3.csv"));
Check(example.IsSuccess && example.Data?.Count == 15, "Bundled example imports all 15 rows");
Check(example.Data![9].Name == "Wp201T713_LinearAxis_1" && example.Data[11].Name == example.Data[9].Name,
    "Example preserves repeated Action names and command index");
Check(example.Data[0].Comment.Replace("\r\n", "\n") == "process select dialog\nMES off only",
    "Example preserves multiline comments");
Check(example.Data[14].Id == "15" && example.Data[14].NodeType == PlcNodeType.CallSequence && example.Data[14].Name == "",
    "Example preserves final unnamed row");
foreach (var sample in new[] { (File: "diagramExample1.mmd", Rows: 6), (File: "diagramExample2.mmd", Rows: 8), (File: "diagramExample3.mmd", Rows: 14) })
{
    var code = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Configs", sample.File));
    Check(code.StartsWith("graph TD") && MermaidRelationsParser.GenerateSummaryResult(code).Rows.Count == sample.Rows,
        $"{sample.File} is deployed and produces {sample.Rows} relation rows");
}

var projectNode = new PlcNodeModel("42", PlcNodeType.Action, bmk: "Axis_Unit", commandIdx: 7, comment: "中文备注\nsecond line")
{
    Peripheral = "Cylinder", Vendor = "VendorA", Type = "TypeA"
};
projectNode.SetPeripheralCatalog(catalog);
var savedProject = new ProjectShareDataModels
{
    PlcNodes = new System.Collections.ObjectModel.ObservableCollection<PlcNodeModel>
    {
        projectNode, new("43", PlcNodeType.CallSequence, name: "Seq_Init", comment: "Initialize")
    },
    OpConItems = new System.Collections.ObjectModel.ObservableCollection<OpConItem>()
};
var projectJson = System.Text.Json.JsonSerializer.Serialize(savedProject);
var reopenedProject = System.Text.Json.JsonSerializer.Deserialize<ProjectShareDataModels>(projectJson)!;
Check(reopenedProject.PlcNodes.Count == 2, "Project JSON restores all PLC rows");
var reopenedNode = reopenedProject.PlcNodes[0];
Check(reopenedNode.Id == "42" && reopenedNode.NodeType == PlcNodeType.Action && reopenedNode.Name == "Axis_Unit_7" &&
    reopenedNode.BMK == projectNode.BMK && reopenedNode.CommandIdx == 7 && reopenedNode.Comment == projectNode.Comment &&
    reopenedNode.Peripheral == "Cylinder" && reopenedNode.Vendor == "VendorA" && reopenedNode.Type == "TypeA",
    "Project JSON preserves all nine PLC fields");
Check(reopenedProject.PlcNodes[1].Name == "Seq_Init", "Project JSON preserves non-Action names");
using (var document = System.Text.Json.JsonDocument.Parse(projectJson))
{
    var savedNode = document.RootElement.GetProperty("PlcNodes")[0];
    Check(!savedNode.TryGetProperty("PeripheralOptions", out _) && !savedNode.TryGetProperty("VendorOptions", out _) &&
        !savedNode.TryGetProperty("TypeOptions", out _) && !savedNode.TryGetProperty("CanSelectPeripheral", out _) &&
        !savedNode.TryGetProperty("Bmk", out _), "Project JSON excludes dropdown options and aliases");
}
reopenedNode.SetPeripheralCatalog(catalog);
Check(reopenedNode.VendorOptions.Contains("VendorA") && reopenedNode.TypeOptions.Contains("TypeA"),
    "Restored PLC rows can reconnect cascading dropdown catalog");
Check(System.Text.Json.JsonSerializer.Deserialize<ProjectShareDataModels>("{\"OpConItems\":[]}")!.PlcNodes.Count == 0,
    "Legacy project without PlcNodes defaults to an empty list");
var emptyProjectJson = System.Text.Json.JsonSerializer.Serialize(new ProjectShareDataModels());
Check(System.Text.Json.JsonSerializer.Deserialize<ProjectShareDataModels>(emptyProjectJson)!.PlcNodes.Count == 0,
    "Empty PLC project list round trips");
RunJumpTerminalTests(Check);

static void RunJumpTerminalTests(Action<bool, string> check)
{
    // 1. Standalone declaration + edge declaration (WebView2 output style)
    var mermaidSelectionJump = @"graph TD
    %% Node Declarations
    A[Reserve_Init]
    B{Reserve_Check}
    C[Reserve_Work]
    J1([JUMP: N000])

    %% Edge Declarations
    A --> B
    B -->|YES| C
    B -->|NO| J1
";
    var parsed = MermaidParser.Parse(mermaidSelectionJump);
    check(parsed.Count == 4 && parsed["J1"].IsJumpNode && parsed["J1"].JumpTarget == "N000" && !parsed["C"].IsJumpNode,
        "MermaidParser recognizes J1([JUMP: N000]) as a Jump terminal node");

    var rel = MermaidRelationsParser.GenerateSummaryResult(mermaidSelectionJump);
    var sfc1 = new SfcPouPrepare(mermaidSelectionJump, rel.Rows.ToList(), new List<PeripheralConfig>()).GenerateSfc();
    var steps1 = sfc1.Elements.OfType<SfcStep>().ToList();
    var jumps1 = sfc1.Elements.OfType<JumpStep>().ToList();
    check(steps1.All(s => !s.AddData.DataElements.SelectMany(d => d.attributes?.AttributeItems ?? new()).Any(a => a.Value.Contains("JUMP"))),
        "Jump terminal node J1 does not generate an SfcStep");
    check(jumps1.Count == 2 && jumps1.All(j => j.TargetName == "N000"),
        "Selection branch ending at J1([JUMP: N000]) emits JumpStep targeting N000 and end loop targets N000");

    // 2. Multi-step branch ending at J1([JUMP: A]) (by node ID) and another inline quoted jump
    var mermaidNodeIdJump = @"graph TD
    A[Reserve_Start] --> B{Reserve_Cond}
    B -->|YES| C[Reserve_Finish]
    B -->|NO| D[Reserve_Retry]
    D --> J1([""JUMP: A""])
";
    var parsed2 = MermaidParser.Parse(mermaidNodeIdJump);
    check(parsed2["J1"].IsJumpNode && parsed2["J1"].JumpTarget == "A",
        "MermaidParser parses inline quoted JUMP node");
    var rel2 = MermaidRelationsParser.GenerateSummaryResult(mermaidNodeIdJump);
    var sfc2 = new SfcPouPrepare(mermaidNodeIdJump, rel2.Rows.ToList(), new List<PeripheralConfig>()).GenerateSfc();
    var stepA = sfc2.Elements.OfType<SfcStep>().First(s => s.Name != "N000" && !s.Name.EndsWith("5"));
    var jumps2 = sfc2.Elements.OfType<JumpStep>().ToList();
    check(jumps2.Any(j => j.TargetName == stepA.Name),
        "J1([JUMP: A]) resolves target node ID A to its generated SFC step name");

    // 3. Linear flow ending at J1([JUMP: Reserve_Start]) (by node label) -> no N999 created
    var mermaidLabelLinearJump = @"graph TD
    A[Reserve_Start] --> B[Reserve_Loop]
    B --> J1([JUMP: Reserve_Start])
";
    var rel3 = MermaidRelationsParser.GenerateSummaryResult(mermaidLabelLinearJump);
    var sfc3 = new SfcPouPrepare(mermaidLabelLinearJump, rel3.Rows.ToList(), new List<PeripheralConfig>()).GenerateSfc();
    var steps3 = sfc3.Elements.OfType<SfcStep>().ToList();
    var stepA3 = steps3.First(s => s.Name != "N000" && !s.Name.EndsWith("5"));
    var jumps3 = sfc3.Elements.OfType<JumpStep>().ToList();
    check(steps3.All(s => s.Name != "N999") && jumps3.Count == 1 && jumps3[0].TargetName == stepA3.Name,
        "Linear flow ending at Jump terminal resolves label target and skips redundant N999");

    // 4. Forward jump to downstream node E (resolved via pending jump mechanism)
    var mermaidForwardJump = @"graph TD
    A[Reserve_Start] --> B{Reserve_Check}
    B -->|SKIP| J1([JUMP: E])
    B -->|NEXT| C[Reserve_Mid]
    C --> E[Reserve_After]
";
    var rel4 = MermaidRelationsParser.GenerateSummaryResult(mermaidForwardJump);
    var sfc4 = new SfcPouPrepare(mermaidForwardJump, rel4.Rows.ToList(), new List<PeripheralConfig>()).GenerateSfc();
    var jumps4 = sfc4.Elements.OfType<JumpStep>().ToList();
    check(jumps4.Any(j => j.TargetName != "E" && j.TargetName.StartsWith("N") && j.TargetName != "N000" && j.TargetName != "N999"),
        "Forward jump terminal J1([JUMP: E]) resolves pending target to E's generated SFC step name");

    var selDiv4 = sfc4.Elements.OfType<SelectionDivergence>().Single();
    var selTrans4 = sfc4.Elements.OfType<SfcTransition>()
        .Where(t => t.ConnectionPointIn.Connections.Any(c => c.RefLocalId == selDiv4.LocalId))
        .ToList();
    var inVars4 = sfc4.Elements.OfType<InVariable>().ToDictionary(v => v.LocalId, v => v.Expression);
    string GetTransExpr4(SfcTransition t) => inVars4[t.Condition.ConnectionPointIn.Connections.Single().RefLocalId];
    var jumpTrans4 = selTrans4.Single(t => jumps4.Any(j => j.ConnectionPointIn.Connections.Any(c => c.RefLocalId == t.LocalId)));
    var normalTrans4 = selTrans4.Single(t => t != jumpTrans4);
    check(GetTransExpr4(normalTrans4) == "_retVal = OK" && GetTransExpr4(jumpTrans4) == "_retVal = JUMP1",
        "Forward jump declared first still keeps normal continuation as _retVal = OK and assigns jump branch to _retVal = JUMP1");

    // 5. Two branches sharing the same Jump terminal node must NOT treat J1 as a convergence step
    var mermaidSharedJump = @"graph TD
    A[Reserve_Start] --> B{Reserve_Check}
    B -->|ERR1| J1([JUMP: N000])
    B -->|ERR2| D[Reserve_Recover]
    D --> J1
    B -->|OK| C[Reserve_Done]
";
    var rel5 = MermaidRelationsParser.GenerateSummaryResult(mermaidSharedJump);
    var sfc5 = new SfcPouPrepare(mermaidSharedJump, rel5.Rows.ToList(), new List<PeripheralConfig>()).GenerateSfc();
    var jumps5 = sfc5.Elements.OfType<JumpStep>().ToList();
    check(jumps5.Count >= 3 && jumps5.All(j => j.TargetName == "N000") &&
          sfc5.Elements.OfType<SfcStep>().Any(s => s.Name == "N999"),
        "Shared Jump terminal node is never treated as a convergence step and emits JumpStep for all jump branches");

    var selDiv5 = sfc5.Elements.OfType<SelectionDivergence>().Single();
    var selConv5 = sfc5.Elements.OfType<SelectionConvergence>().Single();
    var selTrans5 = sfc5.Elements.OfType<SfcTransition>()
        .Where(t => t.ConnectionPointIn.Connections.Any(c => c.RefLocalId == selDiv5.LocalId))
        .ToList();
    var inVars5 = sfc5.Elements.OfType<InVariable>().ToDictionary(v => v.LocalId, v => v.Expression);
    string GetTransExpr5(SfcTransition t) => inVars5[t.Condition.ConnectionPointIn.Connections.Single().RefLocalId];
    var directJumpTrans5 = selTrans5.Single(t => jumps5.Any(j => j.ConnectionPointIn.Connections.Any(c => c.RefLocalId == t.LocalId)));
    var normalTrans5 = selTrans5.Single(t => selConv5.ConnectionPointIns.Any(cp => cp.Connections.Any(c => c.RefLocalId == t.LocalId)));
    var multiStepJumpTrans5 = selTrans5.Single(t => t != directJumpTrans5 && t != normalTrans5);
    check(GetTransExpr5(normalTrans5) == "_retVal = OK" &&
          GetTransExpr5(multiStepJumpTrans5) == "_retVal = JUMP1" &&
          GetTransExpr5(directJumpTrans5) == "_retVal = JUMP2",
        "Normal continuation branch gets _retVal = OK while multi-step and direct jump branches get _retVal = JUMP1 and JUMP2");

    // 6. Validate all non-jump Mermaid nodes exist in PlcNodeTypeTable (ignoring Jump terminal nodes)
    var mermaidParallelSameBranchJump = @"graph TD
    %% Node Declarations
    A[Loc101M101_PreSeparator_3]
    B[Loc103M101_PreSeparator_2]
    C[Loc102M207_Lift_1]
    D[Loc131M501_Rotate_1]
    J1([JUMP: Loc131M501_Rotate_1])
    PrepareEnd_1[Loc103M101_PreSeparator_1]
    PrepareStart_1[Module1.SqS_Module1_Changeover]
    SqS_Module1_Cg_1[B8xx_CodingWpc_2]

    %% Edge Declarations
    B --> C
    B --> J1
    C --> D
    D --> A
    PrepareEnd_1 --> A
    PrepareStart_1 --> B
    PrepareStart_1 --> SqS_Module1_Cg_1
    SqS_Module1_Cg_1 --> PrepareEnd_1
";
    var completePlcNodes = new[]
    {
        new PlcNodeModel("1", PlcNodeType.Action, bmk: "Loc101M101_PreSeparator", commandIdx: 3),
        new PlcNodeModel("2", PlcNodeType.Action, bmk: "Loc103M101_PreSeparator", commandIdx: 2),
        new PlcNodeModel("3", PlcNodeType.Action, bmk: "Loc102M207_Lift", commandIdx: 1),
        new PlcNodeModel("4", PlcNodeType.Action, bmk: "Loc131M501_Rotate", commandIdx: 1),
        new PlcNodeModel("5", PlcNodeType.Action, bmk: "Loc103M101_PreSeparator", commandIdx: 1),
        new PlcNodeModel("6", PlcNodeType.CallSequence, name: "Module1.SqS_Module1_Changeover"),
        new PlcNodeModel("7", PlcNodeType.Action, bmk: "B8xx_CodingWpc", commandIdx: 2),
    };
    var noMissing = MermaidRelationsParser.FindMissingPlcNodes(mermaidParallelSameBranchJump, completePlcNodes);
    check(noMissing.Count == 0,
        "FindMissingPlcNodes passes when all non-jump Mermaid nodes exist in PlcNodeTypeTable (and ignores J1 jump terminal)");

    var partialPlcNodes = completePlcNodes.Where(n => n.Name != "Loc131M501_Rotate_1").ToArray();
    var oneMissing = MermaidRelationsParser.FindMissingPlcNodes(mermaidParallelSameBranchJump, partialPlcNodes);
    check(oneMissing.Count == 1 && oneMissing[0].Id == "D" && oneMissing[0].Label == "Loc131M501_Rotate_1",
        "FindMissingPlcNodes reports Mermaid nodes missing from PlcNodeTypeTable");

    // 7. Duplicate RelationName/Label nodes (D and E both named Loc131M501_Rotate_1):
    //    - UniqueId binding J1([JUMP: D]) resolves unambiguously to D's generated SFC step name
    //    - Legacy duplicate label J1([JUMP: Loc131M501_Rotate_1]) also disambiguates to D via branch reachability
    var mermaidDuplicateLabelById = @"graph TD
    %% Node Declarations
    A[Loc101M101_PreSeparator_3]
    B{Loc103M101_PreSeparator_2}
    C[Loc102M207_Lift_1]
    D[Loc131M501_Rotate_1]
    E[Loc131M501_Rotate_1]
    F[Loc131M431_Gripper_1]
    G[Loc131M431_Gripper_2]
    J1([JUMP: D])
    PrepareEnd_1[Loc103M101_PreSeparator_1]
    PrepareStart_1[Module1.SqS_Module1_Changeover]
    SqS_Module1_Cg_1[B8xx_CodingWpc_2]

    %% Edge Declarations
    B --> C
    B --> J1
    C --> D
    D --> A
    E --> F
    F --> A
    G --> E
    PrepareEnd_1 --> E
    PrepareStart_1 --> B
    PrepareStart_1 --> SqS_Module1_Cg_1
    SqS_Module1_Cg_1 --> G
    SqS_Module1_Cg_1 --> PrepareEnd_1
";
    var rel7Id = MermaidRelationsParser.GenerateSummaryResult(mermaidDuplicateLabelById);
    var sfc7Id = new SfcPouPrepare(mermaidDuplicateLabelById, rel7Id.Rows.ToList(), new List<PeripheralConfig>()).GenerateSfc();
    var jumps7Id = sfc7Id.Elements.OfType<JumpStep>().Where(j => j.TargetName != "N000").ToList();
    check(jumps7Id.Count == 1 && jumps7Id[0].TargetName.StartsWith("N") && jumps7Id[0].TargetName != "D",
        "UniqueId jump J1([JUMP: D]) resolves to D's generated SFC step number even when D and E share the same label");

    var mermaidDuplicateLabelLegacy = mermaidDuplicateLabelById.Replace("J1([JUMP: D])", "J1([JUMP: Loc131M501_Rotate_1])");
    var rel7Legacy = MermaidRelationsParser.GenerateSummaryResult(mermaidDuplicateLabelLegacy);
    var sfc7Legacy = new SfcPouPrepare(mermaidDuplicateLabelLegacy, rel7Legacy.Rows.ToList(), new List<PeripheralConfig>()).GenerateSfc();
    var jumps7Legacy = sfc7Legacy.Elements.OfType<JumpStep>().Where(j => j.TargetName != "N000").ToList();
    check(jumps7Legacy.Count == 1 && jumps7Legacy[0].TargetName == jumps7Id[0].TargetName,
        "Duplicate-label jump J1([JUMP: Loc131M501_Rotate_1]) disambiguates via branch reachability to the same SFC step as J1([JUMP: D])");
}

sealed class ListCatalogStub : IPeripheralCatalogService
{
    public bool Fail { get; set; }
    public PeripheralCatalogResult Load(string filePath) => Fail
        ? new PeripheralCatalogResult(Array.Empty<PeripheralDefinition>(), "test failure")
        : new PeripheralCatalogResult(new[]
        {
            new PeripheralDefinition { Name = "NoVendor" },
            new PeripheralDefinition { Name = "NoType", Vendors = new List<PeripheralVendorDefinition> { new() { Name = "Vendor" } } }
        });
}