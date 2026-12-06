using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace AutoSfcGenerator.Core.Models
{
public enum TwinCatIDEType
{
    VS2013 = 0,
    VS2019 = 1,
    Shell = 2,
    Auto = 3,
    VisualStudio = 4,
    VS2015 = 5,
    VS2017 = 6,
    VS2022 = 7,
    VS2026 = 8
}

public enum PlcOpenSequenceFolderType
{
    NONE_FOLDER,
    NEW_ADD_TREE,
    NEXEED_TREE
}
}
