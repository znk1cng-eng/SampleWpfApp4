using AutoSfcGenerator.Generator.Services;
using AutoSfcGenerator.Generator.Models;
using AutoSfcGenerator.Core.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace AutoSfcGenerator.Generator.Helpers
{
    public class SfcPouPrepare
    {
        // --- dependence idtem ---
        private readonly SfcActionExpressionGenerator _actionGenerator;

        // --- states Field---
        private readonly List<RelationsSummaryRow> _sortedRows;
        private readonly Dictionary<string, GraphNode> _graph;

        private readonly SFC _sfcBody = new();
        private readonly HashSet<string> _processedNodes = new();
        private readonly Dictionary<string, SfcStep> _createdSteps = new();

        // Rendezvous & Jump Tracking
        private readonly HashSet<string> _convergenceNodeIds = new();
        private readonly HashSet<string> _targetOfConnectionIds = new(); // Extremely important optimization for fast lookup of Jump sources
        private readonly HashSet<(string SourceId, string TargetId)> _backEdges = new();
        private readonly Dictionary<string, int> _topoOrder = new();
        private readonly Dictionary<string, HashSet<string>> _forwardReachable = new();
        private readonly Dictionary<string, bool> _allPathsEndInJump = new();
        private readonly Dictionary<string, List<JumpStep>> _pendingJumpSteps = new();

        // calulator
        private int _localIdCounter = 1;
        private int _branchId = 0;
        private int _stepNoCounter = 9;
        private int _currentSelectIndex = -1;
        private BranchContext _tempContext;

        public List<SfcAction> PouActions { get; } = new();

        // --- constant define ---
        private const string InitialStepName = "N000";
        private const string FinishStepName = "N999";
        private const string DoneActionLine = "_env.ChainControl := OpconChainControl.DONE;";
        private const string AlternativeSelectLine = "//TODO add condition here \r\nIF TRUE\r\nTHEN\r\n  _retVal := OK;\r\nELSE\r\n  _retVal := JUMP1;\r\nEND_IF";
        private List<PeripheralConfig> _currentConfigurations;
        // --- pre-compile Regular Expression---
        private static readonly Regex _numberRegex = new Regex(@"\d+", RegexOptions.Compiled);

        /// <summary>
        /// constructor function
        /// </summary>
        public SfcPouPrepare(string mermaidText, List<RelationsSummaryRow> relations, List<PeripheralConfig> CurrentConfigurations)
        {
            // Initialize dependencies (in a real project, it is recommended to inject them through a DI container)
            _actionGenerator = new SfcActionExpressionGenerator();
            _currentConfigurations = CurrentConfigurations;
            _sortedRows = relations
                .OrderBy(s => s.StartTime)
                .ThenBy(s => s.Relations)
                .ThenBy(s => s.ObjectNameActionIoName)
                .ThenBy(s => s.UniqueId)
                .ToList();

            //("--- Step 1: Analysis Mermaid text ---");
            _graph = MermaidParser.Parse(mermaidText);
            //($"Parsing completed, {_graph.Count} nodes found.");

            PreAnalyzeGraph();
        }

        /// <summary>
        /// Pre-analyzes the graph structure to identify back-edges (loops), topological order,
        /// forward reachability, jump-only branches, and true forward convergence points.
        /// </summary>
        private void PreAnalyzeGraph()
        {
            _convergenceNodeIds.Clear();
            _backEdges.Clear();
            _topoOrder.Clear();
            _forwardReachable.Clear();
            _allPathsEndInJump.Clear();

            if (!_graph.Any()) return;

            var startNodes = FindStartNodes();
            var color = new Dictionary<string, int>(); // 0 = unvisited, 1 = visiting, 2 = visited
            var postOrder = new List<string>();

            void Dfs(GraphNode u)
            {
                color[u.Id] = 1;
                if (!u.IsJumpNode)
                {
                    foreach (var edge in u.OutgoingEdges)
                    {
                        if (edge.IsExplicitJump || edge.Target.IsJumpNode) continue;
                        var v = edge.Target;
                        color.TryGetValue(v.Id, out int vColor);
                        if (vColor == 1)
                        {
                            // Cycle-closing back-edge -> always rendered as jumpStep
                            _backEdges.Add((u.Id, v.Id));
                        }
                        else if (vColor == 0)
                        {
                            Dfs(v);
                        }
                    }
                }
                color[u.Id] = 2;
                postOrder.Add(u.Id);
            }

            foreach (var start in startNodes)
            {
                if (!color.ContainsKey(start.Id)) Dfs(start);
            }
            foreach (var node in _graph.Values)
            {
                if (!color.ContainsKey(node.Id)) Dfs(node);
            }

            postOrder.Reverse();
            for (int i = 0; i < postOrder.Count; i++)
            {
                _topoOrder[postOrder[i]] = i;
            }

            // Compute forward in-degree (excluding back-edges and explicit jump edges)
            var forwardInDegree = new Dictionary<string, int>();
            foreach (var node in _graph.Values)
            {
                foreach (var edge in node.OutgoingEdges)
                {
                    if (IsJumpOrBackEdge(node, edge)) continue;
                    forwardInDegree.TryGetValue(edge.Target.Id, out int count);
                    forwardInDegree[edge.Target.Id] = count + 1;
                }
            }

            foreach (var kvp in forwardInDegree)
            {
                if (kvp.Value > 1)
                {
                    _convergenceNodeIds.Add(kvp.Key);
                }
            }

            // Bottom-up forward reachability & jump-only path analysis on the forward DAG
            for (int i = postOrder.Count - 1; i >= 0; i--)
            {
                var id = postOrder[i];
                var node = _graph[id];
                if (node.IsJumpNode)
                {
                    _forwardReachable[id] = new HashSet<string>();
                    _allPathsEndInJump[id] = true;
                    continue;
                }

                var reach = new HashSet<string> { id };
                var forwardTargets = new List<GraphNode>();
                bool hasJumpOrBackOut = false;

                foreach (var edge in node.OutgoingEdges)
                {
                    if (IsJumpOrBackEdge(node, edge))
                    {
                        hasJumpOrBackOut = true;
                        continue;
                    }
                    forwardTargets.Add(edge.Target);
                    if (_forwardReachable.TryGetValue(edge.Target.Id, out var targetReach))
                    {
                        reach.UnionWith(targetReach);
                    }
                }

                _forwardReachable[id] = reach;
                _allPathsEndInJump[id] = forwardTargets.Count == 0
                    ? hasJumpOrBackOut
                    : forwardTargets.All(t => _allPathsEndInJump.TryGetValue(t.Id, out var endsInJump) && endsInJump);
            }
        }

        private List<GraphNode> FindStartNodes()
        {
            var startNodes = _graph.Values.Where(n => !n.IsJumpNode && n.IncomingNodes.Count == 0).ToList();
            if (!startNodes.Any() && _graph.Any())
            {
                // When the start node is also a loop target (no node has in-degree 0),
                // prefer the earliest row in _sortedRows before falling back to graph insertion order.
                var firstRow = _sortedRows?.FirstOrDefault(r => !string.IsNullOrEmpty(r.UniqueId) && _graph.TryGetValue(r.UniqueId, out var gNode) && !gNode.IsJumpNode);
                if (firstRow != null)
                {
                    startNodes.Add(_graph[firstRow.UniqueId]);
                }
                else
                {
                    var fallback = _graph.Values.FirstOrDefault(n => !n.IsJumpNode);
                    if (fallback != null) startNodes.Add(fallback);
                }
            }
            return startNodes;
        }

        private bool IsJumpOrBackEdge(GraphNode source, GraphEdge edge)
            => edge.IsExplicitJump || edge.Target.IsJumpNode || _backEdges.Contains((source.Id, edge.Target.Id));

        private bool CanReachForward(string fromNodeId, string targetNodeId)
        {
            if (string.IsNullOrEmpty(fromNodeId) || string.IsNullOrEmpty(targetNodeId)) return false;
            return _forwardReachable.TryGetValue(fromNodeId, out var reach) && reach.Contains(targetNodeId);
        }

        private bool IsStrictlyDownstreamOf(string candidateNodeId, string referenceNodeId)
        {
            if (string.IsNullOrEmpty(candidateNodeId) || string.IsNullOrEmpty(referenceNodeId)) return false;
            if (candidateNodeId == referenceNodeId) return false;
            return CanReachForward(referenceNodeId, candidateNodeId);
        }

        private int GetTopoIndex(string nodeId)
            => _topoOrder.TryGetValue(nodeId, out int idx) ? idx : int.MaxValue;

        private bool ShouldEmitJumpForEdge(GraphNode source, GraphEdge edge, string stopNodeId)
        {
            if (edge == null) return false;
            if (IsJumpOrBackEdge(source, edge)) return true;

            var targetId = edge.Target.Id;
            if (stopNodeId != null && targetId == stopNodeId) return false;
            if (_createdSteps.ContainsKey(targetId)) return true;
            if (stopNodeId != null && IsStrictlyDownstreamOf(targetId, stopNodeId)) return true;

            return false;
        }

        private RelationsSummaryRow GetOrCreateRow(GraphNode node)
        {
            var row = FindRowByUniqueId(node.Id, _sortedRows);
            if (row != null) return row;

            var label = string.IsNullOrWhiteSpace(node.Label) ? node.Id : node.Label;
            return new RelationsSummaryRow
            {
                UniqueId = node.Id,
                ObjectNameActionIoName = node.Id,
                BMK = label,
                Comments = label
            };
        }

        private void RegisterCreatedStep(string nodeId, SfcStep step)
        {
            if (string.IsNullOrEmpty(nodeId) || step == null) return;
            if (!_createdSteps.ContainsKey(nodeId))
            {
                _createdSteps[nodeId] = step;
            }
            ResolvePendingJumps(nodeId, step.Name);
        }

        private void ResolvePendingJumps(string targetNodeId, string targetStepName)
        {
            if (string.IsNullOrEmpty(targetNodeId) || string.IsNullOrEmpty(targetStepName)) return;
            if (!_pendingJumpSteps.TryGetValue(targetNodeId, out var pendingList)) return;

            foreach (var jumpStep in pendingList)
            {
                jumpStep.TargetName = targetStepName;
                var nameAttr = jumpStep.AddData?.DataElements
                    .Where(d => d.Name == PlcopenXmlNamespaces.SfcElement && d.attributes != null)
                    .SelectMany(d => d.attributes.AttributeItems)
                    .FirstOrDefault(a => a.Guid == PlcopenXmlGuids.ElementNameExpression);
                if (nameAttr != null)
                {
                    nameAttr.Value = targetStepName;
                }
            }

            _pendingJumpSteps.Remove(targetNodeId);
        }

        private GraphNode ResolveJumpTargetNode(string targetRef, GraphNode jumpNode = null)
        {
            if (string.IsNullOrWhiteSpace(targetRef)) return null;
            string trimmed = targetRef.Trim();

            // 1. Exact UniqueId match (preferred, unambiguous)
            if (_graph.TryGetValue(trimmed, out var exactNode) && !exactNode.IsJumpNode)
            {
                return exactNode;
            }

            var idMatch = _graph.Values.FirstOrDefault(n =>
                !n.IsJumpNode && string.Equals(n.Id, trimmed, StringComparison.OrdinalIgnoreCase));
            if (idMatch != null) return idMatch;

            // 2. Support "UniqueId(Label)" display format if entered directly
            int parenIdx = trimmed.IndexOf('(');
            if (parenIdx > 0 && trimmed.EndsWith(")"))
            {
                string prefixId = trimmed.Substring(0, parenIdx).Trim();
                var prefixMatch = _graph.Values.FirstOrDefault(n =>
                    !n.IsJumpNode && string.Equals(n.Id, prefixId, StringComparison.OrdinalIgnoreCase));
                if (prefixMatch != null) return prefixMatch;
            }

            // 3. Label match (unique label, or disambiguated by current branch reachability)
            var labelMatches = _graph.Values
                .Where(n => !n.IsJumpNode && string.Equals(n.Label?.Trim(), trimmed, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (labelMatches.Count == 1) return labelMatches[0];

            if (labelMatches.Count > 1 && jumpNode != null && jumpNode.IncomingNodes.Count > 0)
            {
                var reachableMatches = labelMatches
                    .Where(candidate => jumpNode.IncomingNodes.Any(parent => CanReachForward(parent.Id, candidate.Id)))
                    .ToList();
                if (reachableMatches.Count == 1) return reachableMatches[0];
            }

            return null;
        }

        private JumpStep CreateJumpStep(SfcElementBaseCommon previousElement, GraphNode targetNode, int branchIndex)
        {
            SfcElementBaseCommon sourceElement = previousElement;
            if (sourceElement is not SfcTransition)
            {
                if (sourceElement is SimultaneousConvergence conv)
                {
                    var convTrans = CreateTransition(conv, -1, conv.ConnectionPointIns.Count, 0);
                    _sfcBody.Elements.Add(convTrans);
                    sourceElement = convTrans;
                }
                else
                {
                    var trans = CreateTransition(sourceElement, branchIndex, 0, 0);
                    _sfcBody.Elements.Add(trans);
                    sourceElement = trans;
                }
            }

            string targetName;
            string pendingTargetId = null;
            if (targetNode == null)
            {
                targetName = InitialStepName;
            }
            else if (targetNode.IsJumpNode)
            {
                string explicitTarget = targetNode.JumpTarget?.Trim() ?? string.Empty;
                if (string.IsNullOrEmpty(explicitTarget) ||
                    string.Equals(explicitTarget, InitialStepName, StringComparison.OrdinalIgnoreCase))
                {
                    targetName = InitialStepName;
                }
                else if (string.Equals(explicitTarget, FinishStepName, StringComparison.OrdinalIgnoreCase))
                {
                    targetName = FinishStepName;
                    if (!_createdSteps.ContainsKey(FinishStepName))
                    {
                        pendingTargetId = FinishStepName;
                    }
                }
                else
                {
                    var resolvedNode = ResolveJumpTargetNode(explicitTarget, targetNode);
                    if (resolvedNode != null)
                    {
                        if (_createdSteps.TryGetValue(resolvedNode.Id, out var existingResolvedStep))
                        {
                            targetName = existingResolvedStep.Name;
                        }
                        else
                        {
                            targetName = resolvedNode.Id;
                            pendingTargetId = resolvedNode.Id;
                        }
                    }
                    else
                    {
                        targetName = explicitTarget;
                    }
                }
            }
            else if (_createdSteps.TryGetValue(targetNode.Id, out var existingStep))
            {
                targetName = existingStep.Name;
            }
            else if (string.Equals(targetNode.Id, InitialStepName, StringComparison.OrdinalIgnoreCase))
            {
                targetName = InitialStepName;
            }
            else if (string.Equals(targetNode.Id, FinishStepName, StringComparison.OrdinalIgnoreCase))
            {
                targetName = FinishStepName;
            }
            else
            {
                targetName = targetNode.Id;
                pendingTargetId = targetNode.Id;
            }

            var jumpStep = new JumpStep
            {
                LocalId = GetNextLocalId(),
                TargetName = targetName,
                Position = new Position(),
                AddData = new AddData()
            };
            jumpStep.AddData.DataElements.Add(CreateSfcJumpStepData(jumpStep.TargetName));
            Connect(sourceElement, jumpStep);
            _sfcBody.Elements.Add(jumpStep);

            if (!string.IsNullOrEmpty(pendingTargetId))
            {
                if (!_pendingJumpSteps.TryGetValue(pendingTargetId, out var list))
                {
                    list = new List<JumpStep>();
                    _pendingJumpSteps[pendingTargetId] = list;
                }
                list.Add(jumpStep);
            }

            return jumpStep;
        }

        public SFC GenerateSfc()
        {
            //("\n--- Step 2: Start generate SFC ---");

            // 1. Find the starting nodes
            var startNodes = FindStartNodes();

            // 2. Create the initial step
            CreateInitStep();

            // 3. Process the main flow
            foreach (var startNode in startNodes)
            {
                if (_processedNodes.Contains(startNode.Id)) continue;

                var startRow = FindRowByUniqueId(startNode.Id, _sortedRows);
                if (startRow != null)
                {
                    ProcessNode(startNode, startRow, null, BranchContext.None, false);
                }
                else
                {
                    var nextNode = FindNextNodes(startNode).FirstOrDefault();
                    if (nextNode != null)
                    {
                        var nextRow = FindRowByUniqueId(nextNode.Id, _sortedRows);
                        ProcessNode(nextNode, nextRow, null, BranchContext.None, false);
                    }
                    else
                    {
                        ProcessNode(startNode, GetOrCreateRow(startNode), null, BranchContext.None, false);
                    }
                }
            }

            // 4. Create the finish step and jump
            CreateFinishStep();
            AddJumpStepIfNeeded();

            // Final pass: resolve any pending forward jumps whose target step exists
            foreach (var pendingTargetId in _pendingJumpSteps.Keys.ToList())
            {
                if (_createdSteps.TryGetValue(pendingTargetId, out var resolvedStep))
                {
                    ResolvePendingJumps(pendingTargetId, resolvedStep.Name);
                }
            }

            return _sfcBody;
        }

        // Core recursive logic

        #region Core process control (retaining the original logical structure)

        private (SfcElementBaseCommon element, GraphNode node) ProcessNode(GraphNode currentNode, RelationsSummaryRow row, SfcElementBaseCommon previousElement, BranchContext context, bool skip, int branchIndex = -1, string stopNodeId = null)
        {
            if (currentNode == null) return (previousElement, null);

            // Explicit stop boundary for the current enclosing divergence
            if (!skip && stopNodeId != null && currentNode.Id == stopNodeId)
            {
                _tempContext = context;
                return (previousElement, currentNode);
            }

            // Fallback convergence check when no explicit stopNodeId was computed
            if (!skip && stopNodeId == null && _convergenceNodeIds.Contains(currentNode.Id) && !_createdSteps.ContainsKey(currentNode.Id) && (branchIndex > -1))
            {
                _tempContext = context;
                return (previousElement, currentNode);
            }

            // Already-created step encountered again -> emit jumpStep instead of duplicating
            if (currentNode.IsJumpNode || _createdSteps.ContainsKey(currentNode.Id))
            {
                var jumpBranchIdx = context == BranchContext.Selection ? 0 : branchIndex;
                var jumpStep = CreateJumpStep(previousElement, currentNode, jumpBranchIdx);
                return (jumpStep, null);
            }

            var successors = FindNextNodes(currentNode, false);

            // Branch handling
            if (currentNode.IsDecisionNode)
            {
                var startRow = GetOrCreateRow(currentNode);
                _tempContext = context;
                return HandleSelectDivergence(currentNode, startRow, previousElement, successors, branchIndex, context, stopNodeId);
            }
            if (currentNode.OutgoingEdges.Count > 1)
            {
                var startRow = GetOrCreateRow(currentNode);
                _tempContext = context;
                return HandleDivergence(currentNode, startRow, previousElement, successors, branchIndex, context, stopNodeId);
            }

            // Linear sequence processing
            var startRow1 = GetOrCreateRow(currentNode);
            _tempContext = context;
            if (context == BranchContext.Selection)
            {
                //select
                return GenerateExtendedLinearSequenceSelect(currentNode, startRow1, previousElement, branchIndex, context, stopNodeId);
            }
            //parallel
            return GenerateExtendedLinearSequence(currentNode, startRow1, previousElement, branchIndex, context, stopNodeId);
        }

        private (SfcElementBaseCommon, GraphNode) HandleDivergence(GraphNode currentNode, RelationsSummaryRow row, SfcElementBaseCommon previousElement, List<GraphNode> branches, int branchIndex, BranchContext context, string stopNodeId = null)
        {
            _processedNodes.Add(currentNode.Id);
            var actRow = GetOrCreateRow(currentNode);

            // Use the refactored method to create Steps
            var (mainStep, followUpStep) = CreateStepPair(actRow, previousElement, branchIndex);
            RegisterCreatedStep(currentNode.Id, mainStep);

            var transition = CreateTransition(followUpStep, branchIndex, 0, 0);
            _sfcBody.Elements.Add(transition);
            return GenerateDivergence(transition, branches, context, branchIndex, stopNodeId);
        }

        private (SfcElementBaseCommon, GraphNode) HandleSelectDivergence(GraphNode currentNode, RelationsSummaryRow row, SfcElementBaseCommon previousElement, List<GraphNode> branches, int branchIndex, BranchContext context, string stopNodeId = null)
        {
            _processedNodes.Add(currentNode.Id);
            var actRow = GetOrCreateRow(currentNode);

            var (mainStep, followUpStep) = CreateStepPair(actRow, previousElement, branchIndex);
            RegisterCreatedStep(currentNode.Id, mainStep);

            var selectStep = CreateSelectStep(actRow, followUpStep, branchIndex);
            _sfcBody.Elements.Add(selectStep);

            return GenerateSelectDivergence(selectStep, branches, currentNode, context, branchIndex, stopNodeId);
        }

        private (SfcElementBaseCommon element, GraphNode node) GenerateExtendedLinearSequence(GraphNode currentNode, RelationsSummaryRow row, SfcElementBaseCommon previousElement, int branchIndex, BranchContext context, string stopNodeId = null)
        {
            _processedNodes.Add(currentNode.Id);
            var outEdge = currentNode.OutgoingEdges.FirstOrDefault();
            var nextNode = outEdge?.Target;

            // Back-edge, explicit jump edge, already-created target, or out-of-scope forward jump
            if (outEdge != null && ShouldEmitJumpForEdge(currentNode, outEdge, stopNodeId))
            {
                var (jumpMainStep, jumpFollowUpStep) = CreateStepPair(row, previousElement, branchIndex);
                RegisterCreatedStep(currentNode.Id, jumpMainStep);

                var jumpStep = CreateJumpStep(jumpFollowUpStep, nextNode, branchIndex);
                return (jumpStep, null);
            }

            bool reachesStop = nextNode != null && (
                (stopNodeId != null && nextNode.Id == stopNodeId) ||
                (stopNodeId == null && _convergenceNodeIds.Contains(nextNode.Id)));
            bool isBranchEnd = nextNode == null || reachesStop;

            if (isBranchEnd && branchIndex > -1)
            {
                // Special handling for parallel branch end
                var step = CreateMainStep(row, previousElement, false, branchIndex);
                _sfcBody.Elements.Add(step);
                RegisterCreatedStep(currentNode.Id, step);

                var transition = CreateTransition(step, branchIndex, 0, 0);
                _sfcBody.Elements.Add(transition);

                var (waitStep, branchStep) = CreateWaitBranchStepBlock(row, step, transition, branchIndex);
                _stepNoCounter = GetStepNoIncrease(_stepNoCounter);
                return (branchStep, currentNode);
            }
            else
            {
                // Normal Steps A -> B logic
                var (mainStep, followUpStep) = CreateStepPair(row, previousElement, branchIndex);
                RegisterCreatedStep(currentNode.Id, mainStep);

                if (nextNode == null)
                {
                    return (followUpStep, currentNode);
                }

                if (_processedNodes.Contains(nextNode.Id) || _createdSteps.ContainsKey(nextNode.Id))
                {
                    var jumpStep = CreateJumpStep(followUpStep, nextNode, branchIndex);
                    return (jumpStep, null);
                }

                var transitionToNext = CreateTransition(followUpStep, branchIndex, 0, 0);
                _sfcBody.Elements.Add(transitionToNext);

                return ProcessNode(nextNode, row, transitionToNext, context, false, branchIndex, stopNodeId);
            }
        }

        private (SfcElementBaseCommon element, GraphNode node) GenerateExtendedLinearSequenceSelect(GraphNode currentNode, RelationsSummaryRow row, SfcElementBaseCommon previousElement, int branchIndex, BranchContext context, string stopNodeId = null)
        {
            if (currentNode == null)
            {
                _currentSelectIndex = branchIndex;
                return (previousElement, null);
            }

            _processedNodes.Add(currentNode.Id);
            var outEdge = currentNode.OutgoingEdges.FirstOrDefault();
            var nextNode = outEdge?.Target;

            // Back-edge, explicit jump edge, already-created target, or out-of-scope forward jump
            if (outEdge != null && ShouldEmitJumpForEdge(currentNode, outEdge, stopNodeId))
            {
                var (jumpMainStep, jumpFollowUpStep) = CreateStepPair(row, previousElement, 0);
                RegisterCreatedStep(currentNode.Id, jumpMainStep);

                var jumpStep = CreateJumpStep(jumpFollowUpStep, nextNode, 0);
                _currentSelectIndex = branchIndex;
                return (jumpStep, null);
            }

            bool reachesStop = nextNode != null && (
                (stopNodeId != null && nextNode.Id == stopNodeId) ||
                (stopNodeId == null && _convergenceNodeIds.Contains(nextNode.Id)));
            bool isBranchEnd = nextNode == null || reachesStop;

            if (isBranchEnd && branchIndex > -1)
            {
                var (mainStep, followUpStep) = CreateStepPair(row, previousElement, 0);
                RegisterCreatedStep(currentNode.Id, mainStep);

                var transitionToNext = CreateTransition(followUpStep, 0, 0, 0);
                _sfcBody.Elements.Add(transitionToNext);

                _currentSelectIndex = branchIndex;
                return (transitionToNext, reachesStop ? nextNode : currentNode);
            }
            else
            {
                var (mainStep, followUpStep) = CreateStepPair(row, previousElement, 0);
                RegisterCreatedStep(currentNode.Id, mainStep);

                if (nextNode == null)
                {
                    _currentSelectIndex = branchIndex;
                    return (followUpStep, currentNode);
                }

                if (_processedNodes.Contains(nextNode.Id) || _createdSteps.ContainsKey(nextNode.Id))
                {
                    var jumpStep = CreateJumpStep(followUpStep, nextNode, 0);
                    _currentSelectIndex = branchIndex;
                    return (jumpStep, null);
                }

                var transitionToNext = CreateTransition(followUpStep, 0, 0, 0);
                _sfcBody.Elements.Add(transitionToNext);
                _currentSelectIndex = branchIndex;
                return ProcessNode(nextNode, row, transitionToNext, context, false, branchIndex, stopNodeId);
            }
        }

        private string FindCommonConvergenceNodeId(List<GraphNode> branchTargets, string enclosingStopNodeId, bool requireAllBranches)
        {
            if (branchTargets == null || branchTargets.Count < 2) return null;

            var reachCounts = new Dictionary<string, int>();
            foreach (var target in branchTargets)
            {
                if (!_forwardReachable.TryGetValue(target.Id, out var reach)) continue;
                foreach (var nid in reach)
                {
                    reachCounts.TryGetValue(nid, out int c);
                    reachCounts[nid] = c + 1;
                }
            }

            int minBranches = requireAllBranches ? branchTargets.Count : 2;
            var candidates = reachCounts
                .Where(kvp => kvp.Value >= minBranches)
                .Select(kvp => kvp.Key)
                .Where(nid => string.IsNullOrEmpty(enclosingStopNodeId) || !IsStrictlyDownstreamOf(nid, enclosingStopNodeId))
                .OrderBy(GetTopoIndex)
                .ToList();

            return candidates.FirstOrDefault();
        }

        private (SfcElementBaseCommon element, GraphNode node) GenerateDivergence(SfcElementBaseCommon previousElement, List<GraphNode> branches, BranchContext context, int branchIndex, string enclosingStopNodeId = null)
        {
            var divergence = new SimultaneousDivergence
            {
                LocalId = GetNextLocalId(),
                Name = $"Branch{GetNextBranchId()}",
                Position = new Position(),
                AddData = new AddData()
            };
            Connect(previousElement, divergence);
            for (int c = 0; c < branches.Count; c++)
            {
                divergence.ConnectionPointOuts.Add(new SfcStepOutputConnectionPoint { FormalParameter = "sfc" });
            }
            divergence.AddData.DataElements.Add(CreateSfcDivergenceData(divergence.Name, isSimultaneous: true));
            _sfcBody.Elements.Add(divergence);

            var localConvergenceId = FindCommonConvergenceNodeId(branches, enclosingStopNodeId, requireAllBranches: true);
            var branchStopNodeId = localConvergenceId ?? enclosingStopNodeId;

            var branchEnds = new List<(SfcElementBaseCommon element, GraphNode node)>();
            int i = 0;
            foreach (var branchStartNode in branches)
            {
                var actRow = GetOrCreateRow(branchStartNode);
                var branchEndResult = ProcessNode(branchStartNode, actRow, divergence, BranchContext.Parallel, false, i, branchStopNodeId);
                if (branchEndResult.element != null) branchEnds.Add(branchEndResult);
                i++;
            }
            return GenerateConvergence(branchEnds, context, branchIndex, localConvergenceId, enclosingStopNodeId);
        }

        private (SfcElementBaseCommon element, GraphNode node) GenerateSelectDivergence(SfcElementBaseCommon previousElement, List<GraphNode> branches, GraphNode decisionNode, BranchContext context, int branchIndex, string enclosingStopNodeId = null)
        {
            var name = $"Branch{GetNextBranchId()}";
            var selectDivergence = new SelectionDivergence
            {
                LocalId = GetNextLocalId(),
                Position = new Position(),
                AddData = new AddData()
            };
            Connect(previousElement, selectDivergence);
            for (int c = 0; c < decisionNode.OutgoingEdges.Count; c++)
            {
                selectDivergence.ConnectionPointOuts.Add(new SfcStepOutputConnectionPoint { FormalParameter = "sfc" });
            }
            selectDivergence.AddData.DataElements.Add(CreateSfcDivergenceData(name, isSimultaneous: false));
            _sfcBody.Elements.Add(selectDivergence);

            // Classify outgoing branches into direct jumps, jump-terminated/out-of-scope branches, and normal forward branches
            var directJumpEdges = new HashSet<GraphEdge>();
            var jumpOnlyEdges = new HashSet<GraphEdge>();
            var forwardEdges = new List<GraphEdge>();

            foreach (var edge in decisionNode.OutgoingEdges)
            {
                if (ShouldEmitJumpForEdge(decisionNode, edge, enclosingStopNodeId))
                {
                    directJumpEdges.Add(edge);
                }
                else if (_allPathsEndInJump.TryGetValue(edge.Target.Id, out bool endsOnlyInJump) && endsOnlyInJump)
                {
                    jumpOnlyEdges.Add(edge);
                }
                else if (enclosingStopNodeId != null && !CanReachForward(edge.Target.Id, enclosingStopNodeId))
                {
                    // Multi-step branch exiting outside the enclosing scope (will emit forward jumpStep when reaching downstream node)
                    jumpOnlyEdges.Add(edge);
                }
                else
                {
                    forwardEdges.Add(edge);
                }
            }

            string localConvergenceId = null;
            GraphNode continuationNode = null;
            GraphEdge soleForwardEdge = null;

            if (forwardEdges.Count == 1)
            {
                // Single normal continuation branch + one or more jump branches:
                // Emit only the branch transition inside the selectionDivergence, then continue with
                // the continuation node AFTER selectionConvergence (matches TwinCAT SFC jumpStep layout).
                soleForwardEdge = forwardEdges[0];
                continuationNode = soleForwardEdge.Target;
                localConvergenceId = continuationNode.Id;
            }
            else if (forwardEdges.Count >= 2)
            {
                localConvergenceId = FindCommonConvergenceNodeId(
                    forwardEdges.Select(e => e.Target).ToList(),
                    enclosingStopNodeId,
                    requireAllBranches: false);

                if (localConvergenceId != null)
                {
                    continuationNode = _graph[localConvergenceId];

                    // Any forward branch that bypasses localConvergenceId to a strictly downstream node
                    // is promoted to a forward jump branch relative to localConvergenceId.
                    foreach (var edge in forwardEdges.ToList())
                    {
                        if (!CanReachForward(edge.Target.Id, localConvergenceId))
                        {
                            forwardEdges.Remove(edge);
                            if (IsStrictlyDownstreamOf(edge.Target.Id, localConvergenceId))
                            {
                                directJumpEdges.Add(edge);
                            }
                            else
                            {
                                jumpOnlyEdges.Add(edge);
                            }
                        }
                    }

                    if (forwardEdges.Count == 1)
                    {
                        soleForwardEdge = forwardEdges[0];
                        continuationNode = soleForwardEdge.Target;
                        localConvergenceId = continuationNode.Id;
                    }
                }
            }

            var branchStopNodeId = localConvergenceId ?? enclosingStopNodeId;
            var branchEnds = new List<(SfcElementBaseCommon element, GraphNode node)>();
            int i = 0;

            // Keep normal forward branches first (main trunk: _retVal = OK) and place jump branches after them (_retVal = JUMPx)
            var orderedEdges = decisionNode.OutgoingEdges
                .OrderBy(edge =>
                    directJumpEdges.Contains(edge) ? 2 :
                    jumpOnlyEdges.Contains(edge) ? 1 : 0)
                .ToList();

            foreach (var edge in orderedEdges)
            {
                var transition = CreateTransition(selectDivergence, -1, 0, i);
                _sfcBody.Elements.Add(transition);

                if (directJumpEdges.Contains(edge))
                {
                    var jumpStep = CreateJumpStep(transition, edge.Target, 0);
                    branchEnds.Add((jumpStep, null));
                }
                else if (edge == soleForwardEdge)
                {
                    // Sole forward continuation: empty branch inside divergence, continues after convergence
                    branchEnds.Add((transition, edge.Target));
                }
                else if (localConvergenceId != null && edge.Target.Id == localConvergenceId)
                {
                    // Empty bypass branch directly reaching local convergence
                    branchEnds.Add((transition, edge.Target));
                }
                else
                {
                    var actRow = GetOrCreateRow(edge.Target);
                    var branchEndResult = ProcessNode(edge.Target, actRow, transition, BranchContext.Selection, false, i, branchStopNodeId);
                    if (branchEndResult.element != null) branchEnds.Add(branchEndResult);
                }

                i++;
            }

            return GenerateSelectConvergence(branchEnds, context, branchIndex, continuationNode, enclosingStopNodeId);
        }


        private (SfcElementBaseCommon element, GraphNode node) GenerateConvergence(List<(SfcElementBaseCommon element, GraphNode node)> branchEnds, BranchContext context, int branchIndex, string localConvergenceId = null, string enclosingStopNodeId = null)
        {
            var validBranchEnds = branchEnds.Where(be => be.element != null).ToList();
            if (validBranchEnds.Count <= 1) return validBranchEnds.FirstOrDefault();

            var convergence = new SimultaneousConvergence
            {
                LocalId = GetNextLocalId(),
                Position = new Position(),
                ConnectionPointOuts = new InVariableOutputConnectionPoint()
            };

            foreach (var (element, _) in validBranchEnds) Connect(element, convergence);
            _sfcBody.Elements.Add(convergence);

            GraphNode convergencePointNode = null;
            if (!string.IsNullOrEmpty(localConvergenceId) && _graph.TryGetValue(localConvergenceId, out var plannedNode))
            {
                convergencePointNode = plannedNode;
            }
            else
            {
                var commonSuccessors = FindCommonSuccessors(validBranchEnds.Where(be => be.node != null).ToList());
                if (commonSuccessors.Count == 1)
                {
                    convergencePointNode = commonSuccessors.First();
                }
            }

            if (convergencePointNode != null)
            {
                var transition = CreateTransition(convergence, -1, validBranchEnds.Count, 0);
                _sfcBody.Elements.Add(transition);

                if (enclosingStopNodeId != null && convergencePointNode.Id == enclosingStopNodeId)
                {
                    return (transition, convergencePointNode);
                }

                var actRow = GetOrCreateRow(convergencePointNode);
                return ProcessNode(convergencePointNode, actRow, transition, context, true, branchIndex, enclosingStopNodeId);
            }

            return (convergence, null);
        }

        private (SfcElementBaseCommon element, GraphNode node) GenerateSelectConvergence(List<(SfcElementBaseCommon element, GraphNode node)> branchEnds, BranchContext context, int branchIndex, GraphNode continuationNode = null, string enclosingStopNodeId = null)
        {
            var validBranchEnds = branchEnds.Where(be => be.element != null).ToList();
            if (validBranchEnds.Count <= 1) return validBranchEnds.FirstOrDefault();

            var selectConvergence = new SelectionConvergence
            {
                LocalId = GetNextLocalId(),
                Position = new Position(),
                ConnectionPointOuts = new InVariableOutputConnectionPoint()
            };

            // Connect all branch ends (both normal transitions and jumpStep elements) to selectionConvergence
            foreach (var (element, _) in validBranchEnds) Connect(element, selectConvergence);
            _sfcBody.Elements.Add(selectConvergence);

            if (continuationNode == null)
            {
                return (selectConvergence, null);
            }

            // If this inner selection converged at the enclosing divergence's stop node,
            // return to the enclosing divergence without consuming the stop node here.
            if (enclosingStopNodeId != null && continuationNode.Id == enclosingStopNodeId)
            {
                return (selectConvergence, continuationNode);
            }

            var actRow = GetOrCreateRow(continuationNode);
            return ProcessNode(continuationNode, actRow, selectConvergence, context, true, branchIndex, enclosingStopNodeId);
        }

        private HashSet<GraphNode> FindCommonSuccessors(List<(SfcElementBaseCommon element, GraphNode node)> nodes)
        {
            if (!nodes.Any()) return new HashSet<GraphNode>();
            var successorLists = nodes.Select(be => FindNextNodes(be.node, false)).ToList();
            if (successorLists.Any(list => !list.Any())) return new HashSet<GraphNode>();

            var commonSuccessors = new HashSet<GraphNode>(successorLists.First());
            foreach (var list in successorLists.Skip(1)) commonSuccessors.IntersectWith(list);
            return commonSuccessors;
        }

        private List<GraphNode> FindNextNodes(GraphNode currentNode, bool checkProcessed = true)
        {
            if (currentNode == null) return new List<GraphNode>();
            var query = currentNode.OutgoingEdges
                .Where(e => !IsJumpOrBackEdge(currentNode, e))
                .Select(e => e.Target);
            if (checkProcessed)
            {
                query = query.Where(next => !_processedNodes.Contains(next.Id) && !_createdSteps.ContainsKey(next.Id));
            }
            return query.ToList();
        }

        #endregion

        // ============================================================
        // ============= Refactored Creation Logic Below ==============
        // ============================================================

        /// <summary>
        /// Generic step creation method: Create Step -> Create Attribute -> Create Action -> Associate
        /// </summary>
        private SfcStep CreateAndRegisterStep(string stepName, string description, string actionContent, bool isInitial, SfcElementBaseCommon previousElement)
        {
            var step = new SfcStep
            {
                LocalId = GetNextLocalId(),
                Name = stepName,
                InitialStep = isInitial,
                Position = new Position(),
                AddData = new AddData()
            };

            string actionName = $"_a{stepName}_active";
            step.AddData.DataElements.Add(CreateSfcAttributesData(stepName, description, actionName, isInitial));

            if (previousElement != null)
            {
                Connect(previousElement, step);
            }

            // Register Action if not exists
            if (!string.IsNullOrEmpty(actionContent) && !PouActions.Any(a => a.Name == actionName))
            {
                string comment = string.Empty;
                if (!string.IsNullOrEmpty(description))
                {
                    // [\r\n]+ 表示匹配一个或多个换行/回车符，统一替换为一个空格
                    comment = Regex.Match(description, @"[\r\n]+").Success 
                              ? Regex.Replace(description, @"[\r\n]+", " ") 
                              : description;
                }
                comment = string.IsNullOrEmpty(comment) ? "" : $"// {comment} \n";
                PouActions.Add(new SfcAction
                {
                    Name = actionName,
                    Body = new SfcActionBody
                    {
                        StBody = new StBody
                        {
                            XhtmlContent = new XmlDocument().CreateCDataSection($"{comment}{actionContent}\n")
                        }
                    },
                    AddData = new AddData
                    {
                        DataElements = { new DataElement { Name = PlcopenXmlNamespaces.ObjectId, HandleUnknown = "discard", ObjectId = GenerateGuid() } }
                    }
                });
            }

            return step;
        }

        /// <summary>
        /// Creates a Step A (Start) and Step B (Wait Done) pair.
        /// </summary>
        private (SfcStep mainStep, SfcStep followUpStep) CreateStepPair(RelationsSummaryRow row, SfcElementBaseCommon previousElement, int branchIndex)
        {
            // 1. Create Step A
            var mainStep = CreateMainStep(row, previousElement, false, branchIndex);
            _sfcBody.Elements.Add(mainStep);

            // 2. Transition
            var transition = CreateTransition(mainStep, branchIndex, 0, 0);
            _sfcBody.Elements.Add(transition);

            // 3. Create Step B
            var followUpStep = CreateFollowUpStep(row, mainStep, branchIndex);
            Connect(transition, followUpStep);
            _sfcBody.Elements.Add(followUpStep);

            return (mainStep, followUpStep);
        }

        /// <summary>
        /// Creates a Wait and Branch Step block.
        /// </summary>
        private (SfcStep waitStep, SfcStep waitBranchStep) CreateWaitBranchStepBlock(RelationsSummaryRow row, SfcStep previousStep, SfcElementBaseCommon previousElement, int branchIndex)
        {
            // 1. Wait Step
            var waitStep = CreateMainWaitStep(row, previousStep, previousElement, false, branchIndex);
            _sfcBody.Elements.Add(waitStep);

            // 2. Transition
            var transition = CreateTransition(waitStep, branchIndex, 0, 0);
            _sfcBody.Elements.Add(transition);

            // 3. Branch Step
            var waitBranchStep = CreateWaitBranchStep(waitStep, branchIndex);
            Connect(transition, waitBranchStep);
            _sfcBody.Elements.Add(waitBranchStep);

            return (waitStep, waitBranchStep);
        }

        private SfcStep CreateMainStep(RelationsSummaryRow row, SfcElementBaseCommon previousElement, bool isInitial, int branchIndex)
        {
            row.Number = GetStepNo();
            var stepName = GetFullStepNumber(row.Number);

            // Find the previous connection element (if null)
            if (previousElement == null)
            {
                previousElement = FindLastSfcElement();
            }

            // Generate code using ActionGenerator
            //important! use datasummarytable.comments to find the correct action code, match the bmk name
            var actionCode = _actionGenerator.ActionExpressionCal(branchIndex, row.BMK, row.Comments, _currentConfigurations);

            return CreateAndRegisterStep(stepName, row.Comments, actionCode, isInitial, previousElement);
        }

        private SfcStep CreateMainWaitStep(RelationsSummaryRow row, SfcStep mainStep, SfcElementBaseCommon previousElement, bool isInitial, int branchIndex)
        {
            row.Number = isInitial ? 0 : GetStepNo();
            var stepName = isInitial ? InitialStepName : mainStep.Name.Substring(0, mainStep.Name.Length - 1) + "5";

            var actionCode = ActionCylinderWaitComment(branchIndex, row.BMK);

            return CreateAndRegisterStep(stepName, "wait done", actionCode, isInitial, previousElement);
        }

        private SfcStep CreateFollowUpStep(RelationsSummaryRow row, SfcStep mainStep, int branchIndex)
        {
            var stepName = mainStep.Name.Substring(0, mainStep.Name.Length - 1) + "5";
            // Note: The previous logic did not connect the transition here; the connection is made externally, so previousElement is passed as null.
            var actionCode = ActionCylinderWaitComment(branchIndex, row.BMK);

            return CreateAndRegisterStep(stepName, "wait done", actionCode, false, null);
        }

        private SfcStep CreateWaitBranchStep(SfcStep waitDoneStep, int branchIndex)
        {
            var stepName = waitDoneStep.Name.Substring(0, waitDoneStep.Name.Length - 1) + "9";
            var actionCode = SfcGenerateTool.GetBranchExpressionRet(branchIndex);

            return CreateAndRegisterStep(stepName, "wait other branch", actionCode, false, null);
        }

        private SfcStep CreateSelectStep(RelationsSummaryRow previousRow, SfcElementBaseCommon previousElement, int branchIndex)
        {
            var transition = CreateTransition(previousElement, branchIndex, 0, 0);
            _sfcBody.Elements.Add(transition);

            previousRow.Number = GetStepNo();
            string stepName = GetFullStepNumber(previousRow.Number);

            // Alternative Select Logic
            var step = CreateAndRegisterStep(stepName, "Alternative select", AlternativeSelectLine, false, transition);
            return step;
        }

        private void CreateInitStep()
        {
            string actionCode = SfcGenerateTool.GetBranchExpressionRet(-1); // usually "_retVal := OK;"
            if (string.IsNullOrEmpty(actionCode)) actionCode = "_retVal := OK;";

            var initStep = CreateAndRegisterStep(InitialStepName, "init step", actionCode, true, null);
            initStep.LocalId = "0";
            _sfcBody.Elements.Add(initStep);
            RegisterCreatedStep(InitialStepName, initStep);

            var transition = CreateTransition(initStep, -1, 0, 0);
            _sfcBody.Elements.Add(transition);
        }

        private void CreateFinishStep()
        {
            if (!_sfcBody.Elements.Any()) return;

            var lastElement = FindLastSfcElement();
            var initialStep = _sfcBody.Elements.OfType<SfcStep>().FirstOrDefault(s => s.InitialStep);

            // Do not append N999 after a terminal JumpStep
            if (lastElement == null || lastElement == initialStep || lastElement is JumpStep) return;

            SfcElementBaseCommon previousForFinish;
            if (lastElement is SelectionConvergence || lastElement is SfcTransition)
            {
                // SelectionConvergence / Transition connects directly to a Step in IEC 61131-3 SFC
                previousForFinish = lastElement;
            }
            else if (lastElement is SimultaneousConvergence conv)
            {
                var convTrans = CreateTransition(conv, -1, conv.ConnectionPointIns.Count, 0);
                _sfcBody.Elements.Add(convTrans);
                previousForFinish = convTrans;
            }
            else
            {
                var transition = CreateTransition(lastElement, -1, 0, 0);
                _sfcBody.Elements.Add(transition);
                previousForFinish = transition;
            }

            var finishStep = CreateAndRegisterStep(FinishStepName, "finish step", DoneActionLine, false, previousForFinish);
            _sfcBody.Elements.Add(finishStep);
            RegisterCreatedStep(FinishStepName, finishStep);
        }

        private void AddJumpStepIfNeeded()
        {
            if (!_sfcBody.Elements.Any()) return;

            var lastElement = FindLastSfcElement();
            var initialStep = _sfcBody.Elements.OfType<SfcStep>().FirstOrDefault(s => s.InitialStep);

            // Do not append another jump if the flow already terminates in a JumpStep
            if (lastElement == null || lastElement == initialStep || lastElement is JumpStep) return;

            CreateJumpStep(lastElement, null, -1);
        }

        private SfcElementBaseCommon FindLastSfcElement()
        {
            var allElementIds = _sfcBody.Elements.Select(e => e.LocalId).ToHashSet();
            allElementIds.ExceptWith(_targetOfConnectionIds);

            return allElementIds
                .Select(id => _sfcBody.Elements.First(e => e.LocalId == id))
                .OrderByDescending(e => int.TryParse(e.LocalId, out int val) ? val : 0)
                .FirstOrDefault();
        }

        // --- Helper Methods (Expression Generation) ---

        private SfcTransition CreateTransition(SfcElementBaseCommon previousElement, int branchIndex, int maxBranch, int jumpIndex)
        {
            string expression = "_retVal = OK"; // Default

            if (previousElement is SimultaneousConvergence) expression = GenerateParallelConditionExpression(maxBranch - 1);
            else if (previousElement is SfcStep) expression = GenerateConditionExpression(branchIndex); // Reuse logic if logic is same
            else if (previousElement is SelectionDivergence) expression = $"{GenerateConditionVariable(branchIndex)} = {GenerateJumpVariable(jumpIndex)}";

            var inVar = new InVariable
            {
                LocalId = GetNextLocalId(),
                Expression = expression,
                Position = new Position()
            };
            _sfcBody.Elements.Add(inVar);

            var transition = new SfcTransition
            {
                LocalId = GetNextLocalId(),
                Position = new Position(),
                AddData = new AddData()
            };
            transition.AddData.DataElements.Add(CreateSfcAttributesData(expression, null, null, false, true));

            Connect(previousElement, transition);

            // Connect Condition
            transition.Condition.ConnectionPointIn.Connections.Add(new Connection { RefLocalId = inVar.LocalId });
            _targetOfConnectionIds.Add(inVar.LocalId);

            return transition;
        }

        // Optimized ActionCylinderWaitComment with clearer logic
        public string ActionCylinderWaitComment(int branchId, string bmk)
        {
            // string objectName = "example";
            // var matches = _numberRegex.Matches(bmk); // Use compiled Regex
            // if (matches.Count >= 2)
            // {
            //     objectName = $"Loc{matches[0].Value}M{matches[1].Value}";
            // }
            // else
            // {
            //    //($"Format warning: BMK {bmk} does not match expected pattern.");
            // }
            
            string ActualBmk = "";


            //Module5.Sqs_Module5_Homing 改成 Module5.Sqs_Homing
            if (bmk.ToUpper().Contains("SQS") || bmk.ToUpper().Contains("SQC"))
            {
                int pointIdx = bmk.IndexOf(".");
                if (pointIdx > 0)
                {
                    string first = bmk.Substring(0, pointIdx);
                    string second = bmk.Substring(pointIdx + 1);
                    string actSecond = second.Replace(first + "_", "");
                    ActualBmk = first + "." + actSecond;
                }
                else
                {
                    ActualBmk = bmk;
                }
            }
            else
            {
                int lastUnderscoreIndex = bmk.LastIndexOf('_');
                // 确保找到了下划线，并且下划线不是字符串的最后一个字符 Loc431M711_RotiAxis_12 / Loc431M711_RotiAxis_1
                if (lastUnderscoreIndex >= 0 && (lastUnderscoreIndex == (bmk.Length - 2) || lastUnderscoreIndex == (bmk.Length - 3)))
                {
                    ActualBmk = bmk.Substring(0,lastUnderscoreIndex);
                }
                else
                {
                ActualBmk = bmk;
                }
            }
            string returnVar = GenerateConditionVariable(branchId);
            if ((bmk == "PrepareStart")||(bmk == "PrepareEnd")) { return $"{returnVar} := OK;";}
            else if (bmk.ToUpper().Contains("SQS") || bmk.ToUpper().Contains("SQC")) { return $"{returnVar} := CheckSubChainDone({ActualBmk});";}
            else if (bmk.ToUpper().Contains("T#") ) { return $"{returnVar} := OpconCheckTimeout(_delay);";}
            else if (bmk.ToUpper().Contains("BINIO.") ) { return $"{returnVar} := OK;";}
            else if (bmk.ToUpper().Contains("BOOL.") ) { return $"{returnVar} := OK;";}
            else if (bmk.ToUpper().Contains("RESERVE") ) { return $"{returnVar} := OK;";}
            else if (bmk.ToUpper().Contains("VARIABLE") ) { return $"{returnVar} := OK;";}
            else {return $"{returnVar} := CheckUnitDone({ActualBmk}.Unit, RepeatOnError := FALSE);";}
            
        }

        private string GenerateConditionVariable(int index)
        {
            if (index <= 0) return "_retVal";
            return $"_retVal{index + 1}";
        }

        private string GenerateParallelConditionExpression(int count)
        {
            // Dynamically generate AND expression, replacing the hardcoded switch
            // e.g. 2 -> _retVal = OK AND _retVal2 = OK
            if (count <= 0) return "_retVal = OK";

            var conditions = new List<string>();
            conditions.Add("_retVal = OK");
            for (int i = 2; i <= count + 1; i++)
            {
                conditions.Add($"_retVal{i} = OK");
            }
            return string.Join(" AND ", conditions);
        }
        private string GenerateConditionExpression(int count)
        {

            if (count <= 0) return "_retVal = OK";
            else return ($"_retVal{count+1} = OK");
        }

        private string GenerateJumpVariable(int index)
        {
            if (index <= 0) return "OK"; // Or JUMP1? Based on original code index 0 -> OK
            return $"JUMP{index}";
        }

        // --- Logic Helpers ---

        private string GetNextLocalId() => $"{_localIdCounter++}";
        private string GetNextBranchId() => $"{_branchId++}";
        private int GetStepNo() => ++_stepNoCounter;

        // Replaces the huge if-else
        private int GetStepNoIncrease(int current)
        {
            // Logic: round up to the nearest multiple of 5, with a minimum of 10
            if (current <= 5) return 10;
            int remainder = current % 5;
            if (remainder == 0) return current;
            return current + (5 - remainder);
        }

        private void Connect(SfcElementBaseCommon source, SfcElementBaseCommon target)
        {
            if (source == null || target == null) return;

            var connectionRef = new Connection { RefLocalId = source.LocalId };
            var transitionConnection = new Connection { RefLocalId = source.LocalId, FormalParameter = "sfc" };

            if (target is SfcStep step) step.ConnectionPointIn.Connections.Add(connectionRef);
            else if (target is SfcTransition trans) trans.ConnectionPointIn.Connections.Add(transitionConnection);
            else if (target is JumpStep jump) jump.ConnectionPointIn.Connections.Add(connectionRef);
            else if (target is SimultaneousDivergence div) div.ConnectionPointIns.Connections.Add(connectionRef);
            else if (target is SimultaneousConvergence conv) conv.ConnectionPointIns.Add(new ConnectionPoint { Connections = { transitionConnection } }); // Note: sfc param might be needed here?
            else if (target is SelectionDivergence sd) sd.ConnectionPointIns.Connections.Add(connectionRef);
            else if (target is SelectionConvergence sc) sc.ConnectionPointIns.Add(new ConnectionPoint { Connections = { transitionConnection } });

            _targetOfConnectionIds.Add(source.LocalId);
        }

        public RelationsSummaryRow FindRowByUniqueId(string uniqueIdToFind, List<RelationsSummaryRow> allRows)
        {
            if (string.IsNullOrEmpty(uniqueIdToFind) || allRows == null) return null;
            return allRows.FirstOrDefault(row => row.UniqueId == uniqueIdToFind);
        }

        // --- Static Helpers ---

        public static string GenerateGuid() => Guid.NewGuid().ToString();

        public static string GetFullStepNumber(int number)
        {
            if (number <= 0) return "N010";
            return $"N{number * 10:D3}";
        }

        // Helper to create standard SFC Attribute Data
        public static DataElement CreateSfcAttributesData(string elementName, string description, string actionName = null, bool isInitialStep = false, bool isTransition = false)
        {
            var data = new DataElement
            {
                Name = PlcopenXmlNamespaces.SfcElement,
                HandleUnknown = "implementation",
                attributes = new attributes()
            };

            var items = data.attributes.AttributeItems;
            items.Add(new AttributeItem { Guid = PlcopenXmlGuids.ElementNameExpression, Value = elementName });
            items.Add(new AttributeItem { Guid = PlcopenXmlGuids.EnableLimit, Value = "FALSE" });

            // Only add Counter/Flags if not a transition (simplified based on original code pattern)
            if (!isTransition)
            {
                items.Add(new AttributeItem { Guid = PlcopenXmlGuids.Counter, Value = "0" });
                items.Add(new AttributeItem { Guid = PlcopenXmlGuids.Flags, Value = "FALSE" });
            }

            if (!string.IsNullOrEmpty(description))
            {
                items.Add(new AttributeItem { Guid = PlcopenXmlGuids.Description, Value = description });
            }

            if (isInitialStep || !string.IsNullOrEmpty(actionName))
            {
                items.Add(new AttributeItem { Guid = PlcopenXmlGuids.SetResetAction, Value = isInitialStep ? "TRUE" : "FALSE" });
                if (!string.IsNullOrEmpty(actionName))
                    items.Add(new AttributeItem { Guid = PlcopenXmlGuids.ActionName, Value = actionName });
            }

            if (isTransition)
            {
                items.Add(new AttributeItem { Guid = PlcopenXmlGuids.LastExecutedTransitionIndex, Value = "0" });
            }

            return data;
        }

        public static DataElement CreateSfcJumpStepData(string elementName)
        {
            var data = new DataElement
            {
                Name = PlcopenXmlNamespaces.SfcElement,
                HandleUnknown = "implementation",
                attributes = new attributes()
            };
            data.attributes.AttributeItems.Add(new AttributeItem { Guid = PlcopenXmlGuids.ElementNameExpression, Value = elementName });
            data.attributes.AttributeItems.Add(new AttributeItem { Guid = PlcopenXmlGuids.EnableLimit, Value = "FALSE" });
            return data;
        }

        public static DataElement CreateSfcDivergenceData(string elementName, bool isSimultaneous = true)
        {
            var data = new DataElement
            {
                Name = PlcopenXmlNamespaces.SfcElement,
                HandleUnknown = "implementation",
                attributes = new attributes()
            };
            data.attributes.AttributeItems.Add(new AttributeItem { Guid = PlcopenXmlGuids.ElementNameExpression, Value = elementName });
            data.attributes.AttributeItems.Add(new AttributeItem { Guid = PlcopenXmlGuids.EnableLimit, Value = "FALSE" });
            data.attributes.AttributeItems.Add(new AttributeItem { Guid = PlcopenXmlGuids.simultaneDivergBranch, Value = isSimultaneous ? "TRUE" : "FALSE" });
            return data;
        }
    }
}