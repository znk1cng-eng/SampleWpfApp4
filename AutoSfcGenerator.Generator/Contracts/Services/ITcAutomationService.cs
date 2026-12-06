using AutoSfcGenerator.Core.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace AutoSfcGenerator.Generator.Contracts.Services
{
    public interface ITcAutomationService
    {
        // logCallback parameter permit us to send the tool-generated logs back to the UI in real-time
        Task<bool> InitializeProjectAsync(string projectPath, string tempPlcPath, TwinCatIDEType twinCatTypeSel, Action<string> logCallback, string? customProgId = null);
        Task<bool> ImportProjectAsync(string sfcFilePath, string projectPath, TwinCatIDEType twinCatTypeSel, Action<string> logCallback, string? targetSubFolder = null, string? customProgId = null);
    }
}
