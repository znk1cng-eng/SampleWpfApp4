using EnvDTE;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Threading;
using System.Xml.Linq;
using TCatSysManagerLib;
//using TCatPlcLib;

namespace CreateTwinCATProject
{
    /// <summary>
    /// TwinCAT 工程宿主类型（区分独立 TcXaeShell 与完整 Visual Studio）。
    /// </summary>
    public enum TwinCatHostType
    {
        Auto,
        TcXaeShell,
        VisualStudio
    }

    /// <summary>
    /// 封装所有TwinCAT自动化逻辑的主类。
    /// </summary>
    public class TwinCatAutomator
    {
        // --- TwinCAT XAE Shell ProgID（独立 Shell） ---
        public const string ProgIdTcXaeShell2026 = "TcXaeShell.DTE.18.0";     // TcXaeShell (VS 2026, 64-bit, TwinCAT 3.1 Build 4026+)
        public const string ProgIdTcXaeShell2022 = "TcXaeShell.DTE.17.0";     // TcXaeShell64 (VS 2022, 64-bit, TwinCAT 3.1 Build 4026)
        public const string ProgIdTcXaeShell2017 = "TcXaeShell.DTE.15.0";     // TcXaeShell (VS 2017, 32-bit, TwinCAT 3.1 Build 4024 / 4026)

        // --- Microsoft Visual Studio ProgID（集成 TwinCAT XAE） ---
        public const string ProgIdVs2026 = "VisualStudio.DTE.18.0";           // VS 2026 (64-bit, TwinCAT 3.1 Build 4026+)
        public const string ProgIdVs2022 = "VisualStudio.DTE.17.0";           // VS 2022 (64-bit, TwinCAT 3.1 Build 4026)
        public const string ProgIdVs2019 = "VisualStudio.DTE.16.0";           // VS 2019 (32-bit, TwinCAT 3.1 Build 4024)
        public const string ProgIdVs2017 = "VisualStudio.DTE.15.0";           // VS 2017 (32-bit, TwinCAT 3.1 Build 4024)
        public const string ProgIdVs2015 = "VisualStudio.DTE.14.0";           // VS 2015 (32-bit)
        public const string ProgIdVs2013 = "VisualStudio.DTE.12.0";           // VS 2013 (32-bit)

        /// <summary>
        /// 独立 TwinCAT XAE Shell 候选 ProgID（按版本从新到旧，优先匹配 4026）。
        /// </summary>
        private static readonly string[] ShellProgIds = new[]
        {
            ProgIdTcXaeShell2026,
            ProgIdTcXaeShell2022,
            ProgIdTcXaeShell2017
        };

        /// <summary>
        /// Visual Studio 候选 ProgID（按版本从新到旧，优先匹配 4026）。
        /// </summary>
        private static readonly string[] VisualStudioProgIds = new[]
        {
            ProgIdVs2026,
            ProgIdVs2022,
            ProgIdVs2019,
            ProgIdVs2017,
            ProgIdVs2015,
            ProgIdVs2013
        };

        /// <summary>
        /// 自动匹配顺序（优先 4026 的 64-bit Shell / VS 2022+，再回退到 32-bit Shell 及旧版 VS）。
        /// </summary>
        private static readonly string[] AutoProgIds = new[]
        {
            ProgIdTcXaeShell2026,
            ProgIdTcXaeShell2022,
            ProgIdVs2026,
            ProgIdVs2022,
            ProgIdTcXaeShell2017,
            ProgIdVs2019,
            ProgIdVs2017,
            ProgIdVs2015,
            ProgIdVs2013
        };

        private EnvDTE.DTE dte = null;
        private string solutionPath = @"C:\Temp\MyTwinCATSolution3";
        //private string solutionPath = "";
        private string solutionName = "PlcProject.sln";
        private string solutionFullName;
        private string projectName = "MyTwinCATSolution3";
        private const string plcProjectName = "PlcProject";

        // 如需强制固定某个版本，可在构造时传入 progId，或将下方默认常量改为对应 ProgId 常量
        private const string defaultProgId = null;
        private readonly string specifiedProgId;
        private readonly TwinCatHostType hostType;
        private string progId;

        /// <summary>
        /// 当前实际连接或启动的 DTE ProgID。
        /// </summary>
        public string ActiveProgId => this.progId;


        // --- 新增：用于访问正在运行对象表(ROT)的 P/Invoke 定义 ---
        [DllImport("ole32.dll")]
        private static extern int GetRunningObjectTable(int reserved, out IRunningObjectTable prot);
        [DllImport("ole32.dll")]
        private static extern int CreateBindCtx(int reserved, out IBindCtx ppbc);

        /// <summary>
        /// 构造函数，自动检测并匹配本机已安装的 TwinCAT Shell / Visual Studio 版本（兼容 4026 及旧版）。
        /// </summary>
        public TwinCatAutomator()
            : this(defaultProgId, TwinCatHostType.Auto)
        {
        }

        /// <summary>
        /// 构造函数，支持指定具体的 ProgID 或限定宿主类型（TcXaeShell / VisualStudio）。
        /// </summary>
        /// <param name="progId">可选：指定具体的 ProgID（例如 "TcXaeShell.DTE.17.0" 或 "VisualStudio.DTE.17.0"）。</param>
        /// <param name="hostType">可选：限定宿主类型，当 progId 为空时生效。</param>
        public TwinCatAutomator(string progId, TwinCatHostType hostType = TwinCatHostType.Auto)
        {
            this.specifiedProgId = string.IsNullOrWhiteSpace(progId) ? null : progId.Trim();
            this.hostType = hostType;
            MessageFilter.Register();
        }

        /// <summary>
        /// 获取当前配置下的候选 ProgID 列表。
        /// </summary>
        private string[] GetCandidateProgIds()
        {
            if (!string.IsNullOrEmpty(this.specifiedProgId))
            {
                return new[] { this.specifiedProgId };
            }

            switch (this.hostType)
            {
                case TwinCatHostType.TcXaeShell:
                    return ShellProgIds;
                case TwinCatHostType.VisualStudio:
                    return VisualStudioProgIds;
                default:
                    return AutoProgIds;
            }
        }

        /// <summary>
        /// 按优先级查找已注册的 DTE ProgID 并创建新实例。
        /// </summary>
        private EnvDTE.DTE CreateDteInstance()
        {
            string[] candidates = GetCandidateProgIds();
            List<string> errors = new List<string>();

            foreach (string candidate in candidates)
            {
                Type dteType = Type.GetTypeFromProgID(candidate);
                if (dteType == null)
                {
                    continue;
                }

                try
                {
                    Console.WriteLine($"Starting TwinCAT Automation Interface with ProgID: {candidate}");
                    EnvDTE.DTE instance = (EnvDTE.DTE)Activator.CreateInstance(dteType);
                    this.progId = candidate;
                    return instance;
                }
                catch (Exception ex)
                {
                    errors.Add($"{candidate}: {ex.Message}");
                    if (!string.IsNullOrEmpty(this.specifiedProgId))
                    {
                        throw new InvalidOperationException($"Failed to create DTE instance for specified ProgID '{candidate}': {ex.Message}", ex);
                    }
                    Console.WriteLine($"Warning: Failed to launch '{candidate}' ({ex.Message}), trying next available version...");
                }
            }

            string tried = string.Join(", ", candidates);
            string detail = errors.Count > 0 ? $" Errors: {string.Join(" | ", errors)}" : string.Empty;
            throw new InvalidOperationException($"No registered TwinCAT Shell or Visual Studio DTE ProgID could be started. Checked: {tried}.{detail}");
        }

        /// <summary>
        /// 清理资源，撤销消息过滤器。
        /// </summary>
        public void Shutdown()
        {
            MessageFilter.Revoke();
            Console.WriteLine("Automation task completed, resources have been released.。");
        }

        /// <summary>
        /// 核心功能1：初始化环境。如果项目已存在则打开，否则创建。
        /// </summary>
        /// <param name="customSolutionPath">可选参数，用于指定一个新的项目基础路径。</param>
        public void InitializeEnvironment(string customSolutionPath = null, string plcTempPath = null)
        {
            try
            {
                Console.WriteLine("\n--- Start initializing the environment ---");

                // 如果提供了自定义路径，则更新路径配置
                if (!string.IsNullOrWhiteSpace(customSolutionPath))
                {
                    this.solutionPath = Path.GetDirectoryName(customSolutionPath);
                    if (Directory.Exists(this.solutionPath))
                    {
                        this.solutionFullName = customSolutionPath;
                        int index = customSolutionPath.LastIndexOf('\\');
                        this.solutionName = customSolutionPath.Substring(index + 1);
                        int index1 = this.solutionName.LastIndexOf(".");
                        this.projectName = this.solutionName.Substring(0,index1);
                        Console.WriteLine($"The project path has been set to: {this.solutionPath}");
                    }
                    else
                    {
                        throw new DirectoryNotFoundException($"Error: The provided path '{customSolutionPath}' does not exist.");
                    }
                }

                // --- 步骤1：精确查找已打开目标解决方案的DTE实例 ---
                FindDteInstanceBySolution();

                // 如果已找到并连接，则任务完成
                if (this.dte != null)
                {
                    Console.WriteLine("--- Environment initialization successful (Connected to existing instance a) ---");
                    return;
                }

                // --- 步骤2：如果未找到，则启动一个全新的实例 ---
                Console.WriteLine("No instance of the target solution was found, starting a new instance....");
                this.dte = CreateDteInstance();
                this.dte.MainWindow.Visible = true;
                this.dte.UserControl = true;


                // --- 步骤3：在新实例中打开或创建解决方案 ---
                if (File.Exists(this.solutionFullName))
                {
                    Console.WriteLine($"Opening the solution in a new instance: {this.solutionFullName}");
                    dte.Solution.Open(this.solutionFullName);
                }
                else
                {
                    Console.WriteLine("No solution found, creating in a new instance....");
                    CreateNewSolutionAndProject(plcTempPath);
                }

                Console.WriteLine("--- Environment initialization successful (new instance created) ---");
            }
            catch (Exception ex)
            {
                Console.ForegroundColor = ConsoleColor.Red;
                Console.WriteLine($"An error occurred during initialization.: {ex.Message}");
                Console.ResetColor();
                throw; // 重新抛出异常，以便调用方可以捕获
            }
        }



        ///// <summary>
        ///// 核心功能2：导入指定的SFC XML文件。
        ///// </summary>
        ///// <param name="sfcXmlPath">要导入的SFC XML文件的完整路径</param>
        //public void ImportSfcFile(string customSolutionPath = null, string sfcXmlPath = null)
        //{
        // // 如果提供了自定义路径，则更新路径配置
        // if (!string.IsNullOrWhiteSpace(customSolutionPath))
        // {
        //  if (Directory.Exists(customSolutionPath))
        //  {
        //   this.solutionPath = customSolutionPath;
        //   this.solutionFullName = Path.Combine(this.solutionPath, solutionName);
        //   Console.WriteLine($"The project path has been set to: {this.solutionPath}");
        //  }
        //  else
        //  {
        //   throw new DirectoryNotFoundException($"Error: The provided path '{customSolutionPath}' does not exist.");
        //  }
        // }

        // try
        // {
        //  // 每次执行导入前，都确保已连接到正确的DTE实例
        //  // 如果dte为null，会尝试查找；如果找不到，则抛出错误
        //  if (this.dte == null)
        //  {
        //   FindDteInstanceBySolution();
        //  }

        //  if (this.dte == null)
        //  {
        //   throw new InvalidOperationException("Error: The target solution is not open in any TwinCAT instance. Please call the 'init' command first a.");
        //  }
        //  Console.WriteLine($"\n--- Start importing SFC file: {sfcXmlPath} ---");
        //  if (!File.Exists(sfcXmlPath))
        //  {
        //   throw new FileNotFoundException($"Error: File does not exist {sfcXmlPath}");
        //  }

        //  ITcSysManager4 sysManager = GetSysManager();
        //  string lookupPath = $"TIPC^{plcProjectName}^{plcProjectName} Project.POUs";
        //  Console.WriteLine($"Searching for PLC project node at: {lookupPath}");
        //  ITcSmTreeItem plcProjectNode = sysManager.LookupTreeItem(lookupPath);

        //  if (plcProjectNode == null)
        //  {
        //   lookupPath = $"TIPC^{plcProjectName}^{plcProjectName} Projekt";
        //   Console.WriteLine($"The first search failed, trying an alternate path.: {lookupPath}");
        //   plcProjectNode = sysManager.LookupTreeItem(lookupPath);
        //  }

        //  if (plcProjectNode == null)
        //  {
        //   throw new Exception($"Use the path 'TIPC^{plcProjectName}^{plcProjectName} Project' Or the backup path for the PLC project node was not found. Please confirm the accurate name of the node in TwinCAT.");
        //  }

        //  ITcPlcIECProject importExport = (ITcPlcIECProject)plcProjectNode;
        //  Console.WriteLine($"Currently use PlcOpenImport import '{Path.GetFileName(sfcXmlPath)}'...");
        //  importExport.PlcOpenImport(sfcXmlPath, (int)PLCIMPORTOPTIONS.PLCIMPORTOPTIONS_REPLACE, null, false);
        //  //importExport.PlcOpenImport(sfcXmlPath, (int)PLCIMPORTOPTIONS.PLCIMPORTOPTIONS_REPLACE, "POUs", true);

        //  Console.WriteLine("Saving project...");
        //  dte.ExecuteCommand("File.SaveAll");
        //  Console.WriteLine("--- SFC file import successful ---");
        // }
        // catch (Exception ex)
        // {
        //  Console.ForegroundColor = ConsoleColor.Red;
        //  Console.WriteLine($"An error occurred during the import process.: {ex.Message}");
        //  Console.ResetColor();
        //  throw; // 重新抛出异常
        // }
        //}



        /// <summary>
        /// 核心功能2：导入指定的SFC XML文件。
        /// </summary>
        /// <param name="sfcXmlPath">要导入的SFC XML文件的完整路径</param>
        /// <param name="customSolutionPath">可选：项目解决方案路径，用于在未初始化时查找实例。</param>
        /// <param name="targetSubFolder">可选：目标子文件夹路径（例如 "POUs\MyCode"）。如果为空，则导入到根目录。</param>
        public void ImportSfcFile(string sfcXmlPath, string customSolutionPath = null, string targetSubFolder = null)
        {
            // 如果提供了自定义路径，则更新路径配置
            if (!string.IsNullOrWhiteSpace(customSolutionPath))
            {
                this.solutionPath = Path.GetDirectoryName(customSolutionPath);
                if (Directory.Exists(this.solutionPath))
                {
                    this.solutionFullName = customSolutionPath;
                    this.solutionPath = Path.GetDirectoryName(customSolutionPath);
                    int index = customSolutionPath.LastIndexOf('\\');
                    this.solutionName = customSolutionPath.Substring(index + 1);
                    int index1 = this.solutionName.LastIndexOf(".");
                    this.projectName = this.solutionName.Substring(0,index1);
                    Console.WriteLine($"The project path has been set to: {this.solutionPath}");
                }
                else
                {
                    throw new DirectoryNotFoundException($"Error: The provided path '{customSolutionPath}' does not exist.");
                }
            }

            try
            {
                // 1. 先更新解决方案路径配置 (修复参数错位导致的路径错误)
                //UpdateSolutionPath(customSolutionPath);

                // 2. 确保已连接到正确的DTE实例
                if (this.dte == null)
                {
                    FindDteInstanceBySolution();
                }

                if (this.dte == null)
                {
                    throw new InvalidOperationException("Error: The target solution is not open in any TwinCAT instance. Please ensure the project path is correct or call 'init' first.");
                }

                Console.WriteLine($"\n--- Start importing SFC file: {sfcXmlPath} ---");
                if (!File.Exists(sfcXmlPath))
                {
                    throw new FileNotFoundException($"Error: File not exist {sfcXmlPath}");
                }

                ITcSysManager4 sysManager = GetSysManager();
                // "TIPC"是PLC节点, plcProjectName是项目名, "GenerateSfc Project"是PLC项目下的根节点
                string lookupPath = $"TIPC^{plcProjectName}^{plcProjectName} Project";
                Console.WriteLine($"Searching for the PLC project node at: {lookupPath}");
                ITcSmTreeItem plcProjectNode = sysManager.LookupTreeItem(lookupPath);

                if (plcProjectNode == null)
                {
                    lookupPath = $"TIPC^{plcProjectName}^{plcProjectName} Projekt";
                    Console.WriteLine($"First search failed, trying the alternative path: {lookupPath}");
                    plcProjectNode = sysManager.LookupTreeItem(lookupPath);
                }

                if (plcProjectNode == null)
                {
                    throw new Exception($"Could not find PLC project node using path 'TIPC^{plcProjectName}^{plcProjectName} Project' or alternative path. Please confirm the node name in TwinCAT.");
                }

                // --- 处理 PLCopen XML 导入路径 ---
                // 注意：ITcPlcIECProject.PlcOpenImport 的第 3 个参数 bstrSelection 使用点号 '.' 分隔（不是 '\'）。
                // 同时，AutoSfcGenerator 生成的 sfc.xml 已在 <ProjectStructure> 中包含完整目录结构，
                // 此时传 "" + bSubTree=true 可直接按 XML 内置目录结构导入，避免 couldn't select path 或目录重复嵌套。
                ITcPlcIECProject importExport = (ITcPlcIECProject)plcProjectNode;
                string importSelection = "";
                if (!string.IsNullOrWhiteSpace(targetSubFolder))
                {
                    string[] pathSegments = targetSubFolder
                        .Split(new[] { '\\', '/', '^', '.' }, StringSplitOptions.RemoveEmptyEntries)
                        .Select(s => s.Trim())
                        .Where(s => s.Length > 0)
                        .ToArray();

                    string dotPath = string.Join(".", pathSegments);

                    if (XmlHasFolderStructure(sfcXmlPath))
                    {
                        Console.WriteLine($"XML already defines <ProjectStructure> folders. Importing with empty selection to preserve XML structure (target: '{dotPath}').");
                        importSelection = "";
                    }
                    else if (!string.IsNullOrEmpty(dotPath))
                    {
                        importSelection = dotPath;
                        Console.WriteLine($"XML has no <Folder> structure. Using dot-separated selection path: '{importSelection}'.");
                    }
                }
                else
                {
                    Console.WriteLine("No subfolder specified. Importing using XML structure / project root...");
                }

                // 执行导入
                Console.WriteLine($"Executing PlcOpenImport with selection: '{(string.IsNullOrEmpty(importSelection) ? "<ALL/XML_STRUCTURE>" : importSelection)}'...");
                importExport.PlcOpenImport(sfcXmlPath, (int)PLCIMPORTOPTIONS.PLCIMPORTOPTIONS_REPLACE, importSelection, true);

                Console.WriteLine("Saving project...");
                dte.ExecuteCommand("File.SaveAll");
                Console.WriteLine("--- SFC file imported successfully ---");
            }
            catch (Exception ex)
            {
                Console.ForegroundColor = ConsoleColor.Red;
                Console.WriteLine($"An error occurred during the import: {ex.Message}");
                Console.ResetColor();
                throw; // 重新抛出异常
            }
        }
        /// <summary>
        /// 检查 PLCopen XML 中的 &lt;ProjectStructure&gt; 是否已包含 &lt;Folder&gt; 层级结构。
        /// </summary>
        private static bool XmlHasFolderStructure(string sfcXmlPath)
        {
            try
            {
                XDocument doc = XDocument.Load(sfcXmlPath);
                XElement projectStructure = doc.Descendants()
                    .FirstOrDefault(e => e.Name.LocalName == "ProjectStructure");
                if (projectStructure == null)
                {
                    return false;
                }

                return projectStructure.Elements().Any(e => e.Name.LocalName == "Folder");
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// 递归检查并创建 PLC 文件夹结构。
        /// </summary>
        /// <param name="rootNode">PLC项目根节点</param>
        /// <param name="folderPath">要检查/创建的相对路径 (例如 "POUs\Station\Module1")</param>
        private void EnsureFoldersExist(ITcSmTreeItem rootNode, string folderPath)
        {
            string[] folders = folderPath.Split(new char[] { '\\' }, StringSplitOptions.RemoveEmptyEntries);
            ITcSmTreeItem currentNode = rootNode;

            foreach (string folderName in folders)
            {
                // 尝试查找子节点
                ITcSmTreeItem nextNode = currentNode.LookupChild(folderName);

                // 如果没找到，则创建它
                if (nextNode == null)
                {
                    Console.WriteLine($"Folder '{folderName}' not found. Creating it...");
                    // 73 是 TwinCAT PLC 文件夹的标准 SubType
                    // 第三个参数传 null，第四个参数传 null (或者是文件夹名称作为 vInfo，视版本而定，通常 null 即可)
                    nextNode = currentNode.CreateChild(folderName, 73, null, null);
                }

                if (nextNode == null)
                {
                    throw new Exception($"Failed to find or create folder '{folderName}' under '{currentNode.Name}'.");
                }

                // 移动到下一级
                currentNode = nextNode;
            }
        }




        /// <summary>
        /// 遍历正在运行的对象表(ROT)，查找并设置已打开目标解决方案的DTE实例。
        /// </summary>
        private void FindDteInstanceBySolution()
        {
            IRunningObjectTable rot;
            IEnumMoniker enumMoniker;
            IBindCtx bindCtx;
            IMoniker[] moniker = new IMoniker[1];

            if (GetRunningObjectTable(0, out rot) != 0)
            {
                this.dte = null;
                return;
            }

            string[] candidateProgIds = GetCandidateProgIds();

            rot.EnumRunning(out enumMoniker);
            enumMoniker.Reset();
            CreateBindCtx(0, out bindCtx);

            while (enumMoniker.Next(1, moniker, IntPtr.Zero) == 0)
            {
                string displayName;
                moniker[0].GetDisplayName(bindCtx, null, out displayName);

                if (string.IsNullOrEmpty(displayName))
                {
                    continue;
                }

                string matchedProgId = candidateProgIds.FirstOrDefault(id =>
                    displayName.IndexOf(id, StringComparison.OrdinalIgnoreCase) >= 0);

                if (matchedProgId != null)
                {
                    object comObject;
                    rot.GetObject(moniker[0], out comObject);
                    EnvDTE.DTE dteInstance = comObject as EnvDTE.DTE;

                    if (dteInstance != null)
                    {
                        try
                        {
                            string openSolutionFullName = dteInstance.Solution?.FullName;
                            if (!string.IsNullOrEmpty(openSolutionFullName) &&
                                openSolutionFullName.Equals(this.solutionFullName, StringComparison.OrdinalIgnoreCase))
                            {
                                Console.WriteLine($"Successfully connected to the opened one. '{solutionFullName}' TwinCAT instance ({matchedProgId}).");
                                this.progId = matchedProgId;
                                this.dte = dteInstance;
                                this.dte.MainWindow.Visible = true;
                                return;
                            }
                        }
                        catch (COMException) { continue; } // 忽略无解决方案或无法访问的实例
                    }
                }
            }
            this.dte = null; // 如果循环结束仍未找到，确保dte为null
        }


        /// <summary>
        /// 解析 TwinCAT 项目模板路径（兼容 TwinCAT 3.1 Build 4026 的 Program Files 路径及 4024 及更早版本的 C:\TwinCAT 路径）。
        /// </summary>
        private static string ResolveProjectTemplatePath()
        {
            const string relativeTemplatePath = @"Components\Base\PrjTemplate\TwinCAT Project.tsproj";
            List<string> candidatePaths = new List<string>();

            string tc3Dir = Environment.GetEnvironmentVariable("TWINCAT3DIR");
            if (!string.IsNullOrWhiteSpace(tc3Dir))
            {
                candidatePaths.Add(Path.Combine(tc3Dir.Trim(), relativeTemplatePath));
            }

            // TwinCAT 3.1 Build 4026 默认安装路径
            candidatePaths.Add(Path.Combine(@"C:\Program Files (x86)\Beckhoff\TwinCAT\3.1", relativeTemplatePath));
            candidatePaths.Add(Path.Combine(@"C:\Program Files\Beckhoff\TwinCAT\3.1", relativeTemplatePath));
            // TwinCAT 3.1 Build 4024 及更早版本默认安装路径
            candidatePaths.Add(Path.Combine(@"C:\TwinCAT\3.1", relativeTemplatePath));

            foreach (string path in candidatePaths.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (File.Exists(path))
                {
                    return path;
                }
            }

            throw new FileNotFoundException(
                $"TwinCAT project template 'TwinCAT Project.tsproj' was not found. Checked paths: {string.Join("; ", candidatePaths)}");
        }

        private void CreateNewSolutionAndProject(string plcTemplatePath = null)
        {
            string projectTemplatePath = ResolveProjectTemplatePath();
            //general
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string projectDir = Directory.GetParent(baseDir).Parent.Parent.FullName;

            if (!Directory.Exists(this.solutionPath)) Directory.CreateDirectory(this.solutionPath);
            dte.Solution.Create(this.solutionPath, Path.GetFileNameWithoutExtension(solutionName));
            dte.Solution.SaveAs(this.solutionFullName);

            var project = dte.Solution.AddFromTemplate(projectTemplatePath, Path.Combine(this.solutionPath, projectName), projectName, false);
            System.Threading.Thread.Sleep(1000);

            var plcConfig = FindPlcConfigNode();
            var plcProjectItem = plcConfig.CreateChild(plcProjectName, 0, null, plcTemplatePath);

            dte.ExecuteCommand("File.SaveAll");
        }

        private ITcSysManager4 GetSysManager()
        {
            Project tcProject = FindTwinCATProject();
            return (ITcSysManager4)tcProject.Object;
        }

        private ITcSmTreeItem FindPlcConfigNode()
        {
            Project tcProject = FindTwinCATProject();
            var plcNodeItem = tcProject.ProjectItems.Item("PLC");
            if (plcNodeItem == null)
            {
                throw new Exception("The 'PLC' node was not found in the TwinCAT project!");
            }
            return (ITcSmTreeItem)plcNodeItem.Object;
        }

        private Project FindTwinCATProject()
        {
            foreach (Project proj in dte.Solution.Projects)
            {
                if (proj.Name == projectName)
                {
                    return proj;
                }
            }
            throw new Exception($"TwinCAT project not found in the solution. '{projectName}'");
        }
    }
    class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            Console.OutputEncoding = Encoding.UTF8;

            string specifiedProgId = null;
            TwinCatHostType hostType = TwinCatHostType.Auto;
            List<string> positionalArgs = new List<string>();

            foreach (string arg in args)
            {
                if (arg.StartsWith("--progid=", StringComparison.OrdinalIgnoreCase))
                {
                    specifiedProgId = arg.Substring("--progid=".Length).Trim();
                }
                else if (arg.StartsWith("--host=", StringComparison.OrdinalIgnoreCase))
                {
                    string hostValue = arg.Substring("--host=".Length).Trim().ToLowerInvariant();
                    if (hostValue == "shell" || hostValue == "tcxaeshell")
                    {
                        hostType = TwinCatHostType.TcXaeShell;
                    }
                    else if (hostValue == "vs" || hostValue == "visualstudio")
                    {
                        hostType = TwinCatHostType.VisualStudio;
                    }
                    else
                    {
                        hostType = TwinCatHostType.Auto;
                    }
                }
                else
                {
                    positionalArgs.Add(arg);
                }
            }

            var automator = new TwinCatAutomator(specifiedProgId, hostType);

            try
            {
                if (positionalArgs.Count == 0)
                {
                    Console.WriteLine("Error: Command line arguments are required.");
                    Console.WriteLine("Usage:");
                    Console.WriteLine("  YourApp.exe init [\"Optional project path\"] [\"Optional PLC template path\"] [--host=auto|shell|vs] [--progid=<ProgID>]");
                    Console.WriteLine("  YourApp.exe import \"<SFC_XML_The complete path of the file>\" [\"Optional project path\"] [\"Optional target subfolder\"] [--host=auto|shell|vs] [--progid=<ProgID>]");
                    return 1; // 返回错误代码
                }

                string command = positionalArgs[0].ToLower();
                switch (command)
                {
                    case "init":
                        string customPath = positionalArgs.Count > 1 ? positionalArgs[1] : null;
                        string plcTempPath = positionalArgs.Count > 2 ? positionalArgs[2] : null;
                        automator.InitializeEnvironment(customPath, plcTempPath);
                        break;

                    case "import":
                        string sfcPath = positionalArgs.Count > 1 ? positionalArgs[1] : null;
                        string solutionPathArg = positionalArgs.Count > 2 ? positionalArgs[2] : null;
                        string targetSubFolder = positionalArgs.Count > 3 ? positionalArgs[3] : null;
                        automator.ImportSfcFile(sfcPath, solutionPathArg, targetSubFolder);
                        break;

                    default:
                        Console.WriteLine($"Error: Unknown command '{command}'");
                        return 1;
                }
            }
            catch (Exception ex)
            {
                Console.ForegroundColor = ConsoleColor.Red;
                Console.WriteLine($"\nA serious error occurred during program execution.: {ex.Message}");
                Console.WriteLine(ex.StackTrace);
                Console.ResetColor();
                return 1; // 返回错误代码
            }
            finally
            {
                automator.Shutdown();
            }

            return 0; // 成功完成
        }
    }


    // --- 消息过滤器保持不变 ---
    public class MessageFilter : IOleMessageFilter
    {
        [DllImport("Ole32.dll")]
        private static extern int CoRegisterMessageFilter(IOleMessageFilter newFilter, out IOleMessageFilter oldFilter);
        public static void Register() => CoRegisterMessageFilter(new MessageFilter(), out _);
        public static void Revoke() => CoRegisterMessageFilter(null, out _);
        int IOleMessageFilter.HandleInComingCall(int dwCallType, IntPtr hTaskCaller, int dwTickCount, IntPtr lpInterfaceInfo) => 0;
        int IOleMessageFilter.RetryRejectedCall(IntPtr hTaskCallee, int dwTickCount, int dwRejectType)
        {
            if (dwRejectType == 2) { System.Threading.Thread.Sleep(100); return 99; }
            return -1;
        }
        int IOleMessageFilter.MessagePending(IntPtr hTaskCallee, int dwTickCount, int dwPendingType) => 2;
    }

    [ComImport(), Guid("00000016-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IOleMessageFilter
    {
        [PreserveSig] int HandleInComingCall(int dwCallType, IntPtr hTaskCaller, int dwTickCount, IntPtr lpInterfaceInfo);
        [PreserveSig] int RetryRejectedCall(IntPtr hTaskCallee, int dwTickCount, int dwRejectType);
        [PreserveSig] int MessagePending(IntPtr hTaskCallee, int dwTickCount, int dwPendingType);
    }
}

