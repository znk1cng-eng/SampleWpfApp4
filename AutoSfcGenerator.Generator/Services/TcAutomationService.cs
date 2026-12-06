using Microsoft.Extensions.Logging;
using AutoSfcGenerator.Generator.Contracts.Services;
using AutoSfcGenerator.Core.Models;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace AutoSfcGenerator.Generator.Services
{
    public class TcAutomationService : ITcAutomationService
    {
        private readonly ILogger<TcAutomationService> _logger;

        public TcAutomationService(ILogger<TcAutomationService> logger)
        {
            _logger = logger;
        }
        public async Task<bool> InitializeProjectAsync(string projectPath, string tempPlcPath, TwinCatIDEType twinCatTypeSel, Action<string> logCallback, string? customProgId = null)
        {
            // Use Task.Run to ensure it runs on a background thread
            return await Task.Run(() =>
            {
                logCallback($"[Automation] Calling tools to initialize project...");

                string arguments = $"init \"{projectPath}\" \"{tempPlcPath}\"";

                // Call internal method to execute
                bool success = ExecuteAutomator(arguments, twinCatTypeSel, customProgId, logCallback);

                if (success)
                {
                    logCallback("[Automation] Initialization successful!");
                }
                else
                {
                    logCallback("[Automation] Initialization failed.");
                }

                return success;
            });
        }

        public async Task<bool> ImportProjectAsync(string sfcFilePath, string projectPath, TwinCatIDEType twinCatTypeSel, Action<string> logCallback, string? targetSubFolder = null, string? customProgId = null)
        {
            // Use Task.Run to ensure it runs on a background thread
            return await Task.Run(() =>
            {
                logCallback($"[Automation] Calling tools to import project...");

                string arguments = string.IsNullOrWhiteSpace(targetSubFolder)
                    ? $"import \"{sfcFilePath}\" \"{projectPath}\""
                    : $"import \"{sfcFilePath}\" \"{projectPath}\" \"{targetSubFolder}\"";

                // Call internal method to execute
                bool success = ExecuteAutomator(arguments, twinCatTypeSel, customProgId, logCallback);

                if (success)
                {
                    logCallback("[Automation] Import successful!");
                }
                else
                {
                    logCallback("[Automation] Import failed.");
                }

                return success;
            });
        }

        private static string BuildHostOption(TwinCatIDEType twinCatTypeSel, string? customProgId = null)
        {
            if (!string.IsNullOrWhiteSpace(customProgId))
            {
                return $"--progid={customProgId.Trim()}";
            }

            return twinCatTypeSel switch
            {
                TwinCatIDEType.Auto => "--host=auto",
                TwinCatIDEType.Shell => "--host=shell",
                TwinCatIDEType.VisualStudio => "--host=vs",
                TwinCatIDEType.VS2026 => "--progid=VisualStudio.DTE.18.0",
                TwinCatIDEType.VS2022 => "--progid=VisualStudio.DTE.17.0",
                TwinCatIDEType.VS2019 => "--progid=VisualStudio.DTE.16.0",
                TwinCatIDEType.VS2017 => "--progid=VisualStudio.DTE.15.0",
                TwinCatIDEType.VS2015 => "--progid=VisualStudio.DTE.14.0",
                TwinCatIDEType.VS2013 => "--progid=VisualStudio.DTE.12.0",
                _ => "--host=auto"
            };
        }

        private bool ExecuteAutomator(string arguments, TwinCatIDEType twinCatTypeSel, string? customProgId, Action<string> logCallback)
        {
            try
            {
                const string exeName = "ConsoleApp2.exe";
                string exePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Tool", exeName);

                if (!File.Exists(exePath))
                {
                    logCallback($"[ERROR] Tool not found at {exePath}");
                    _logger.LogError("Tool not found at {Path}", exePath);
                    return false;
                }

                string hostOption = BuildHostOption(twinCatTypeSel, customProgId);
                string fullArguments = $"{arguments} {hostOption}";

                var startInfo = new ProcessStartInfo
                {
                    FileName = exePath,
                    Arguments = fullArguments,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8,
                    CreateNoWindow = true
                };

                using (var process = Process.Start(startInfo))
                {
                    if (process == null) return false;

                    Task<string> outputTask = process.StandardOutput.ReadToEndAsync();
                    Task<string> errorTask = process.StandardError.ReadToEndAsync();

                    process.WaitForExit();
                    Task.WaitAll(outputTask, errorTask);

                    string output = outputTask.Result;
                    string error = errorTask.Result;

                    if (!string.IsNullOrEmpty(output)) logCallback($"[TOOL]: {output}");
                    if (!string.IsNullOrEmpty(error)) logCallback($"[TOOL ERROR]: {error}");

                    return process.ExitCode == 0;
                }
            }
            catch (Exception ex)
            {
                logCallback($"[EXCEPTION]: {ex.Message}");
                _logger.LogError(ex, "Error executing automator");
                return false;
            }
        }
    }
}
