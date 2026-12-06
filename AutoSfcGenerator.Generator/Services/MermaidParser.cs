using AutoSfcGenerator.Generator.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace AutoSfcGenerator.Generator.Services;
public static class MermaidParser
{
    private static readonly (string Shape, Regex Regex)[] NodePatterns = new[]
    {
        ("circle", new Regex(@"^([a-zA-Z0-9_]+)\(\((.*)\)\)$", RegexOptions.Compiled)),
        ("subroutine", new Regex(@"^([a-zA-Z0-9_]+)\[\[(.*)\]\]$", RegexOptions.Compiled)),
        ("stadium", new Regex(@"^([a-zA-Z0-9_]+)\(\[(.*)\]\)$", RegexOptions.Compiled)),
        ("rhombus", new Regex(@"^([a-zA-Z0-9_]+)\{(.*)\}$", RegexOptions.Compiled)),
        ("round", new Regex(@"^([a-zA-Z0-9_]+)\((.*)\)$", RegexOptions.Compiled)),
        ("rect", new Regex(@"^([a-zA-Z0-9_]+)\[(.*)\]$", RegexOptions.Compiled)),
        ("bare", new Regex(@"^([a-zA-Z0-9_]+)$", RegexOptions.Compiled))
    };

    private static readonly Regex ArrowTokenRegex = new Regex(@"(-\.->|==>|-->|---)(\|([^|]*)\|)?", RegexOptions.Compiled);
    private static readonly Regex DashLabelArrowRegex = new Regex(@"--\s+([^-][^\r\n]*?)\s+-->", RegexOptions.Compiled);
    private static readonly Regex JumpLabelRegex = new Regex(@"^JUMP\s*[:：]\s*(.+)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static bool TryParseJumpTarget(string? label, out string target)
    {
        target = string.Empty;
        if (string.IsNullOrWhiteSpace(label))
        {
            return false;
        }

        var match = JumpLabelRegex.Match(label.Trim());
        if (!match.Success)
        {
            return false;
        }

        target = match.Groups[1].Value.Trim();
        return !string.IsNullOrEmpty(target);
    }

    public static Dictionary<string, GraphNode> Parse(string mermaidText)
    {
        if (string.IsNullOrWhiteSpace(mermaidText))
        {
            return new Dictionary<string, GraphNode>();
        }

        var nodes = new Dictionary<string, GraphNode>();
        var lines = mermaidText.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);

        foreach (var rawLine in lines)
        {
            var line = Regex.Replace(rawLine, @"%%.*$", string.Empty).Trim();
            if (string.IsNullOrEmpty(line) ||
                line.StartsWith("graph ", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("flowchart ", StringComparison.OrdinalIgnoreCase) ||
                Regex.IsMatch(line, @"^(classDef|class|style|click|subgraph|end$)", RegexOptions.IgnoreCase))
            {
                continue;
            }

            // 规范化 "A -- 文本 --> B" 形式为 "A -->|文本| B"
            line = DashLabelArrowRegex.Replace(line, "-->|$1|");

            var matches = ArrowTokenRegex.Matches(line);
            if (matches.Count == 0)
            {
                ParseNodeToken(line, nodes);
                continue;
            }

            int cursor = 0;
            GraphNode? prevNode = null;

            foreach (Match match in matches)
            {
                string segment = line.Substring(cursor, match.Index - cursor).Trim();
                GraphNode? currentNode = ParseNodeToken(segment, nodes);
                cursor = match.Index + match.Length;

                if (prevNode != null && currentNode != null)
                {
                    string arrowSymbol = match.Groups[1].Value;
                    string label = match.Groups[3].Success ? Unquote(match.Groups[3].Value) : string.Empty;
                    AddEdgeIfAbsent(prevNode, currentNode, label, arrowSymbol);
                }

                prevNode = currentNode;
            }

            string tail = line.Substring(cursor).Trim();
            if (!string.IsNullOrEmpty(tail))
            {
                GraphNode? tailNode = ParseNodeToken(tail, nodes);
                if (prevNode != null && tailNode != null)
                {
                    Match lastMatch = matches[matches.Count - 1];
                    string arrowSymbol = lastMatch.Groups[1].Value;
                    string label = lastMatch.Groups[3].Success ? Unquote(lastMatch.Groups[3].Value) : string.Empty;
                    AddEdgeIfAbsent(prevNode, tailNode, label, arrowSymbol);
                }
            }
        }

        return nodes;
    }

    private static void AddEdgeIfAbsent(GraphNode sourceNode, GraphNode targetNode, string label, string arrowSymbol)
    {
        if (!sourceNode.OutgoingEdges.Any(e => e.Target == targetNode))
        {
            sourceNode.OutgoingEdges.Add(new GraphEdge(targetNode, label, arrowSymbol));
        }

        if (!targetNode.IncomingNodes.Contains(sourceNode))
        {
            targetNode.IncomingNodes.Add(sourceNode);
        }
    }

    private static GraphNode? ParseNodeToken(string token, Dictionary<string, GraphNode> nodes)
    {
        string trimmed = token.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return null;
        }

        foreach (var (shape, regex) in NodePatterns)
        {
            var match = regex.Match(trimmed);
            if (!match.Success)
            {
                continue;
            }

            string id = match.Groups[1].Value;
            bool hasDeclaration = match.Groups.Count > 2 && match.Groups[2].Success;
            bool isDecision = hasDeclaration && shape == "rhombus";
            string label = hasDeclaration ? Unquote(match.Groups[2].Value) : id;
            string jumpTarget = string.Empty;
            bool isJump = hasDeclaration && TryParseJumpTarget(label, out jumpTarget);

            return RegisterOrUpdateNode(nodes, id, label, isDecision, isJump, jumpTarget, hasDeclaration);
        }

        return null;
    }

    private static string Unquote(string text)
    {
        string trimmed = text.Trim();
        if (trimmed.Length >= 2 && trimmed.StartsWith("\"") && trimmed.EndsWith("\""))
        {
            return trimmed.Substring(1, trimmed.Length - 2);
        }
        return trimmed;
    }

    private static GraphNode RegisterOrUpdateNode(
        Dictionary<string, GraphNode> nodes,
        string id,
        string label,
        bool isDecision,
        bool isJump,
        string jumpTarget,
        bool hasDeclaration)
    {
        if (!nodes.TryGetValue(id, out var node))
        {
            node = new GraphNode(id, label)
            {
                IsDecisionNode = hasDeclaration && isDecision,
                IsJumpNode = hasDeclaration && isJump,
                JumpTarget = hasDeclaration && isJump ? jumpTarget : string.Empty
            };
            nodes[id] = node;
        }
        else if (hasDeclaration)
        {
            node.Label = label;
            node.IsDecisionNode = isDecision;
            node.IsJumpNode = isJump;
            node.JumpTarget = isJump ? jumpTarget : string.Empty;
        }
        return node;
    }
}