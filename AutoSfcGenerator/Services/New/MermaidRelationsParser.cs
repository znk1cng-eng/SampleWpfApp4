using AutoSfcGenerator.Core.Models;
using AutoSfcGenerator.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using System.Xml;

namespace AutoSfcGenerator.Services
{
    /// <summary>
    /// Mermaid 关系汇总表解析生成服务。
    /// 根据 Mermaid 流程图代码解析所有连线，生成基于 CIROS-Planner 规范的 RelationsSummaryRowResult。
    /// </summary>
    public static class MermaidRelationsParser
    {
        public static RelationsSummaryRowResult GenerateSummaryResult(string mermaidCode)
        {
            var result = new RelationsSummaryRowResult();
            if (string.IsNullOrWhiteSpace(mermaidCode))
                return result;

            var nodeRegistry = new Dictionary<string, NodeInfo>(StringComparer.OrdinalIgnoreCase);
            var edges = new List<RawEdge>();

            using var reader = new StringReader(mermaidCode);
            string? line;
            while ((line = reader.ReadLine()) != null)
            {
                line = Regex.Replace(line, @"%%.*$", "").Trim();
                if (string.IsNullOrWhiteSpace(line))
                    continue;

                // 忽略系统关键字行
                if (Regex.IsMatch(line, @"^(graph|flowchart)\s+", RegexOptions.IgnoreCase) ||
                    Regex.IsMatch(line, @"^(classDef|class|style|click|subgraph|end$)", RegexOptions.IgnoreCase))
                {
                    continue;
                }

                // 规范化 "A -- 文本 --> B" 为 "A -->|文本| B"
                line = Regex.Replace(line, @"--\s+([^-][^\n]*?)\s+-->", "-->|$1|");

                // 匹配连线箭头: -.-> | ==> | --> | --- 带可选文本 |label|
                var arrowRegex = new Regex(@"(->|->>|-\.->|==>|-->|---)(\|([^|]*)\|)?");
                var matches = arrowRegex.Matches(line);

                if (matches.Count == 0)
                {
                    // 独立节点定义，注册节点
                    ParseAndRegisterNode(line, nodeRegistry);
                    continue;
                }

                int cursor = 0;
                string? prevNodeId = null;

                foreach (Match match in matches)
                {
                    string segment = line.Substring(cursor, match.Index - cursor).Trim();
                    string? nodeId = ParseAndRegisterNode(segment, nodeRegistry);
                    cursor = match.Index + match.Length;

                    if (!string.IsNullOrEmpty(prevNodeId) && !string.IsNullOrEmpty(nodeId))
                    {
                        string arrowSymbol = match.Groups[1].Value;
                        string label = match.Groups[3].Success ? Unquote(match.Groups[3].Value) : "";
                        edges.Add(new RawEdge
                        {
                            SourceId = prevNodeId,
                            TargetId = nodeId,
                            Label = label,
                            ArrowSymbol = arrowSymbol
                        });
                    }
                    prevNodeId = nodeId;
                }

                string tail = line.Substring(cursor).Trim();
                if (!string.IsNullOrEmpty(tail))
                {
                    string? tailNodeId = ParseAndRegisterNode(tail, nodeRegistry);
                    if (!string.IsNullOrEmpty(prevNodeId) && !string.IsNullOrEmpty(tailNodeId) && matches.Count > 0)
                    {
                        var lastMatch = matches[matches.Count - 1];
                        string arrowSymbol = lastMatch.Groups[1].Value;
                        string label = lastMatch.Groups[3].Success ? Unquote(lastMatch.Groups[3].Value) : "";
                        edges.Add(new RawEdge
                        {
                            SourceId = prevNodeId,
                            TargetId = tailNodeId,
                            Label = label,
                            ArrowSymbol = arrowSymbol
                        });
                    }
                }
            }

            // 计算节点的全图入度 (In-Degree) -> 用来判断 Relations (汇入口)
            var inDegrees = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var edge in edges)
            {
                if (!inDegrees.ContainsKey(edge.TargetId))
                    inDegrees[edge.TargetId] = 0;
                inDegrees[edge.TargetId]++;
            }

            // 查找起始节点（优先选取入度为 0 的非跳转节点，若无则取最先出现的源节点）
            string? startNodeId = null;
            foreach (var kvp in nodeRegistry)
            {
                string nid = kvp.Key;
                if (Regex.IsMatch(kvp.Value.Label ?? string.Empty, @"^JUMP\s*[:：]\s*", RegexOptions.IgnoreCase))
                {
                    continue;
                }
                int inDeg = inDegrees.TryGetValue(nid, out var d) ? d : 0;
                if (inDeg == 0)
                {
                    startNodeId = nid;
                    break;
                }
            }

            if (startNodeId == null && edges.Count > 0)
            {
                startNodeId = edges[0].SourceId;
            }
            else if (startNodeId == null && nodeRegistry.Count > 0)
            {
                using var enumerator = nodeRegistry.Keys.GetEnumerator();
                if (enumerator.MoveNext())
                {
                    startNodeId = enumerator.Current;
                }
            }

            // 多轮更新节点到达/完成绝对时间 nodeEndTimeMap
            var nodeEndTimeMap = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrEmpty(startNodeId))
            {
                nodeEndTimeMap[startNodeId] = 10.0;
            }

            for (int pass = 0; pass < 2; pass++)
            {
                foreach (var edge in edges)
                {
                    string src = edge.SourceId;
                    string tgt = edge.TargetId;

                    if (!nodeEndTimeMap.ContainsKey(src))
                    {
                        nodeEndTimeMap[src] = 10.0;
                    }

                    double srcTime = nodeEndTimeMap[src];
                    bool isMerge = inDegrees.TryGetValue(tgt, out var d) && d > 1;

                    if (isMerge)
                    {
                        double maxSrcTime = srcTime;
                        foreach (var e in edges)
                        {
                            if (string.Equals(e.TargetId, tgt, StringComparison.OrdinalIgnoreCase))
                            {
                                double sTime = nodeEndTimeMap.GetValueOrDefault(e.SourceId, 10.0);
                                if (sTime > maxSrcTime) maxSrcTime = sTime;
                            }
                        }
                        nodeEndTimeMap[tgt] = maxSrcTime + 10.0;
                    }
                    else
                    {
                        if (!nodeEndTimeMap.ContainsKey(tgt))
                        {
                            nodeEndTimeMap[tgt] = srcTime + 10.0;
                        }
                        else
                        {
                            nodeEndTimeMap[tgt] = Math.Max(nodeEndTimeMap[tgt], srcTime + 10.0);
                        }
                    }
                }
            }

            // 维护非合流节点使用次数（Instance 字典）；合流节点 Instance 固定保持为 1
            var targetInstanceMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            int rowNumber = 1;

            // 1. 最开始那个节点单独添加一行到表格的第一行
            if (!string.IsNullOrEmpty(startNodeId))
            {
                var startInfo = GetOrCreateNodeInfo(startNodeId, nodeRegistry);
                string startLabel = string.IsNullOrEmpty(startInfo.Label) ? startNodeId : startInfo.Label;
                int startInDegree = inDegrees.TryGetValue(startNodeId, out var deg) ? deg : 0;
                int startRelations = startInDegree > 1 ? startInDegree : 1;

                targetInstanceMap[startNodeId] = 1;

                var startRow = new RelationsSummaryRow
                {
                    Number = rowNumber++,
                    ObjectNameActionIoName = $"{startNodeId}",
                    UniqueId = $"{startNodeId}",
                    Instance = 1,
                    Relations = startRelations,
                    RelationName = startLabel,
                    SourceId = $"{startNodeId}",
                    IsJump = false,
                    StartTime = 0.0,
                    EndTime = 10.0,
                    RelType = "5",
                    Comments = string.IsNullOrEmpty(startInfo.Label) ? startNodeId : startInfo.Label,
                    Type = "5",
                    InputIndex = "0",
                    StepName = "",
                    OutputIndex = "-1",
                    BMK = startLabel
                };

                result.Rows.Add(startRow);
            }

            // 2. 依次生成后续连线行
            foreach (var edge in edges)
            {
                string sourceId = edge.SourceId;
                string targetId = edge.TargetId;

                var sourceInfo = GetOrCreateNodeInfo(sourceId, nodeRegistry);
                var targetInfo = GetOrCreateNodeInfo(targetId, nodeRegistry);

                string bmkDef = string.IsNullOrEmpty(targetInfo.Label) ? targetId : targetInfo.Label;

                // RelationName 显示 code 中箭头左边 [] 或 {} 中的内容 (source label)
                string relationName = string.IsNullOrEmpty(sourceInfo.Label) ? sourceId : sourceInfo.Label;

                // Relations: 若在图中的总入度 > 1，则为合流节点/汇入口（值为入度数），否则参考规范为 1
                int totalInDegree = inDegrees.TryGetValue(targetId, out var deg) ? deg : 0;
                bool isMergeNode = totalInDegree > 1;
                int relations = isMergeNode ? totalInDegree : 1;

                // Instance 计算：对于合流节点，Instance 不需要加 1，固定为 1；非合流节点每次被指向加 1
                int targetInstance;
                if (isMergeNode)
                {
                    targetInstance = 1;
                    targetInstanceMap[targetId] = 1;
                }
                else
                {
                    if (!targetInstanceMap.ContainsKey(targetId))
                        targetInstanceMap[targetId] = 0;
                    targetInstanceMap[targetId]++;
                    targetInstance = targetInstanceMap[targetId];
                }

                // SourceInstance: 如果 sourceId 之前分配过 targetInstance 且非 0，取其值，否则默认为 1
                int sourceInstance = targetInstanceMap.TryGetValue(sourceId, out var sInst) ? sInst : 1;

                // SourceId: 显示 code 中 id 值加 '_' 加 Instance (例如 F_1)
                string formattedSourceId = $"{sourceId}_{sourceInstance}";

                // IsJump: 表示当前连线是选择分支的连线 (即源节点是选择分支节点/菱形 {})
                bool isJump = string.Equals(sourceInfo.Shape, "rhombus", StringComparison.OrdinalIgnoreCase);

                // 计算 StartTime 和 EndTime（绝对时间，单条连线固定时长为 10）
                double startTime, endTime;
                double sourceEndTime = nodeEndTimeMap.GetValueOrDefault(sourceId, 10.0);

                if (isMergeNode)
                {
                    // 汇合节点：指向同一个汇合节点的所有连线，其 EndTime 完全相同
                    endTime = nodeEndTimeMap.GetValueOrDefault(targetId, sourceEndTime + 10.0);
                    startTime = endTime - 10.0;
                }
                else
                {
                    // 分支节点：从同一个源节点引出的多条分支连线，其 StartTime 完全相同
                    startTime = sourceEndTime;
                    endTime = startTime + 10.0;
                }

                string relType = string.IsNullOrEmpty(edge.ArrowSymbol) || edge.ArrowSymbol == "-->" || edge.ArrowSymbol == "->" ? "5" : edge.ArrowSymbol;
                string comments = !string.IsNullOrEmpty(edge.Label) ? edge.Label : bmkDef;

                var row = new RelationsSummaryRow
                {
                    Number = rowNumber++,
                    //TargetNodeId = startNodeId,//TODO
                    UniqueId = $"{targetId}",
                    ObjectNameActionIoName = $"{targetId}",
                    Instance = targetInstance,
                    Relations = relations,
                    RelationName = relationName,
                    SourceId = $"{sourceId}",
                    IsJump = isJump,
                    StartTime = startTime,
                    EndTime = endTime,
                    RelType = relType,
                    Comments = comments,
                    Type = "5",
                    InputIndex = "0",
                    StepName = "",
                    OutputIndex = "-1",
                    BMK = bmkDef
                };

                result.Rows.Add(row);
            }

            foreach (var entry in nodeRegistry)
            {
                if (string.Equals(entry.Key, startNodeId, StringComparison.OrdinalIgnoreCase) ||
                    edges.Any(edge => string.Equals(edge.TargetId, entry.Key, StringComparison.OrdinalIgnoreCase))) continue;
                var label = string.IsNullOrEmpty(entry.Value.Label) ? entry.Key : entry.Value.Label;
                result.Rows.Add(new RelationsSummaryRow
                {
                    Number = rowNumber++, ObjectNameActionIoName = $"{entry.Key}", BMK = label,
                    Instance = 1, Relations = 0, RelationName = $"{entry.Key}", SourceId = $"{entry.Key}",
                    StartTime = 0, EndTime = 10, Type = "5", RelType = "5", InputIndex = "0",
                    OutputIndex = "-1", StepName = "", Comments = label
                });
            }
            return result;
        }

        public static IReadOnlyList<(string Id, string Label)> FindMissingPlcNodes(string? mermaidCode, IEnumerable<PlcNodeModel>? plcNodes)
        {
            var parsedNodes = AutoSfcGenerator.Generator.Services.MermaidParser.Parse(mermaidCode ?? string.Empty);
            var plcNodeNames = (plcNodes ?? Enumerable.Empty<PlcNodeModel>())
                .Select(n => n?.Name?.Trim())
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var missing = new List<(string Id, string Label)>();
            foreach (var node in parsedNodes.Values)
            {
                if (node.IsJumpNode)
                {
                    continue;
                }

                var label = (node.Label ?? string.Empty).Trim();
                if (string.IsNullOrEmpty(label) || !plcNodeNames.Contains(label))
                {
                    missing.Add((node.Id, string.IsNullOrEmpty(label) ? node.Id : label));
                }
            }

            return missing;
        }

        private static NodeInfo GetOrCreateNodeInfo(string nodeId, Dictionary<string, NodeInfo> registry)
        {
            if (registry.TryGetValue(nodeId, out var info))
            {
                return info;
            }
            var newInfo = new NodeInfo { Id = nodeId, Label = nodeId, Shape = "rect" };
            registry[nodeId] = newInfo;
            return newInfo;
        }

        private static string Unquote(string text)
        {
            text = text.Trim();
            if (text.Length >= 2 && text.StartsWith("\"") && text.EndsWith("\""))
            {
                return text.Substring(1, text.Length - 1);
            }
            return text;
        }

        private class NodeInfo
        {
            public string Id { get; set; } = string.Empty;
            public string Label { get; set; } = string.Empty;
            public string Shape { get; set; } = string.Empty;
        }

        private class RawEdge
        {
            public string SourceId { get; set; } = string.Empty;
            public string TargetId { get; set; } = string.Empty;
            public string Label { get; set; } = string.Empty;
            public string ArrowSymbol { get; set; } = string.Empty;
        }

        private static readonly (string Shape, Regex Reg)[] NodePatterns = new[]
        {
            ("circle", new Regex(@"^([A-Za-z0-9_\u4e00-\u9fa5]+)\(\((.*)\)\)$")),
            ("subroutine", new Regex(@"^([A-Za-z0-9_\u4e00-\u9fa5]+)\[\[(.*)\]\]$")),
            ("stadium", new Regex(@"^([A-Za-z0-9_\u4e00-\u9fa5]+)\(\[(.*)\]\)$")),
            ("rhombus", new Regex(@"^([A-Za-z0-9_\u4e00-\u9fa5]+)\{(.*)\}$")),
            ("round", new Regex(@"^([A-Za-z0-9_\u4e00-\u9fa5]+)\((.*)\)$")),
            ("rect", new Regex(@"^([A-Za-z0-9_\u4e00-\u9fa5]+)\[(.*)\]$")),
            ("bare", new Regex(@"^([A-Za-z0-9_\u4e00-\u9fa5]+)$"))
        };

        private static string? ParseAndRegisterNode(string token, Dictionary<string, NodeInfo> registry)
        {
            string t = token.Trim();
            foreach (var (shape, reg) in NodePatterns)
            {
                var m = reg.Match(t);
                if (m.Success)
                {
                    string id = m.Groups[1].Value;
                    bool hasLabel = m.Groups.Count > 2 && m.Groups[2].Success;
                    string label = hasLabel ? Unquote(m.Groups[2].Value) : id;

                    if (registry.TryGetValue(id, out var existing))
                    {
                        if (hasLabel)
                        {
                            existing.Label = label;
                            existing.Shape = shape;
                        }
                    }
                    else
                    {
                        registry[id] = new NodeInfo
                        {
                            Id = id,
                            Label = label,
                            Shape = shape
                        };
                    }
                    return id;
                }
            }
            return null;
        }
    }
}
