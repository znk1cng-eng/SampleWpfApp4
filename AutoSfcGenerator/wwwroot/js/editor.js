// editor.js
// Mermaid 流程图"图形化编辑"引擎。
// 维护一个简单的图模型 { direction, nodes: Map<id,{id,label,shape}>, edges: [{from,to,label,arrow}] }
// 所有图形编辑操作都会重新生成 Mermaid 源码 -> 调用 mermaid.render() 渲染 SVG -> 把源码回传给宿主(C#)。
// 宿主也可以随时把左侧代码框的文本通过 setCode 命令发给这里，重新解析并渲染（此时不回传，避免循环）。

(function () {
  "use strict";

  /** @type {{direction:string, nodes: Record<string,{id:string,label:string,shape:string}>, edges: Array<{from:string,to:string,label:string,arrow:string}>}} */
  let model = { direction: "TD", nodes: {}, edges: [] };

  let connectMode = false;
  let connectSource = null;
  let selectedNodeId = null;
  let selectedEdgeIndex = null;
  let renderCounter = 0;
  let showNodeId = false;

  let placementMode = "auto"; // "auto" | "manual"
  let layoutMode = "hierarchical"; // "hierarchical" | "adaptive"
  let showGrid = false;
  let zoomLevel = 1.0;
  /** @type {Record<string, {x: number, y: number}>} */
  let customPositions = {};

  // 撤销/重做：保存模型的深拷贝快照
  const MAX_HISTORY = 100;
  let undoStack = [];
  let redoStack = [];

  function cloneModel(m) {
    return JSON.parse(JSON.stringify(m));
  }

  /** 在每次修改模型前调用，记录变更前的状态 */
  function pushHistory() {
    undoStack.push(cloneModel(model));
    if (undoStack.length > MAX_HISTORY) undoStack.shift();
    redoStack = [];
  }

  function undo() {
    if (undoStack.length === 0) {
      postStatus("没有可撤销的操作");
      return;
    }
    redoStack.push(cloneModel(model));
    model = undoStack.pop();
    clearSelection();
    applyModelChange();
    postStatus("已撤销");
  }

  function redo() {
    if (redoStack.length === 0) {
      postStatus("没有可重做的操作");
      return;
    }
    undoStack.push(cloneModel(model));
    model = redoStack.pop();
    clearSelection();
    applyModelChange();
    postStatus("已重做");
  }

  const diagramEl = document.getElementById("diagram");

  // ---------------- 宿主通信 ----------------

  function post(type, extra) {
    const payload = Object.assign({ type }, extra || {});
    if (window.chrome && window.chrome.webview) {
      // 注意：postMessage 会自动把对象做 JSON 转换后传给宿主的
      // WebMessageAsJson，这里不要再手动 JSON.stringify，否则宿主收到的
      // 会是一个"JSON 字符串的字符串"，GetProperty 会失败导致同步丢失。
      window.chrome.webview.postMessage(payload);
    }
  }

  function postStatus(message) { post("status", { message }); }
  function postError(message) { post("error", { message }); }
  function postCodeUpdated(code) { post("codeUpdated", { code }); }

  if (window.chrome && window.chrome.webview) {
    window.chrome.webview.addEventListener("message", (evt) => {
      let msg = evt.data;
      if (typeof msg === "string") {
        try { msg = JSON.parse(msg); } catch (e) { return; }
      }
      handleHostMessage(msg);
    });
  }

  function handleHostMessage(msg) {
    if (!msg || !msg.type) return;
    switch (msg.type) {
      case "setCode":
        loadFromHost(msg.code || "");
        break;
      case "command":
        handleCommand(msg.name, msg.value);
        break;
    }
  }

  function handleCommand(name, value) {
    switch (name) {
      case "setViewOptions":
        if (!value) break;
        placementMode = value.placementMode === "manual" ? "manual" : "auto";
        layoutMode = value.layoutMode === "adaptive" ? "adaptive" : "hierarchical";
        document.body.classList.toggle("mode-manual", placementMode === "manual");
        showNodeId = !!value.showNodeId;
        connectMode = !!value.connectMode;
        setShowGrid(value.showGrid);
        break;
      case "addNode": addNodeInteractive(); break;
      case "addNodeWithLabel": addNodeWithLabel(value); break;
      case "addJumpNode": addJumpNodeInteractive(); break;
      case "addJumpNodeWithTarget": addJumpNodeWithTarget(value); break;
      case "setConnectMode":
        connectMode = !!value;
        connectSource = null;
        clearConnectHighlight();
        postStatus(connectMode ? "连接模式：请点击起点节点" : "已退出连接模式");
        break;
      case "setPlacementMode": setPlacementMode(value); break;
      case "setLayoutMode": setLayoutMode(value); break;
      case "setShowGrid": setShowGrid(value); break;
      case "zoomIn": zoomIn(); break;
      case "zoomOut": zoomOut(); break;
      case "zoomReset": zoomReset(); break;
      case "renameSelected": renameSelectedInteractive(); break;
      case "renameNode":
        if (value && model.nodes[value.nodeId] && model.nodes[value.nodeId].label === value.originalLabel) {
          renameNode(value.nodeId, value.label);
        }
        break;
      case "deleteSelected": deleteSelected(); break;
      case "toggleNodeType": toggleNodeType(value); break;
      case "setShowNodeId":
        showNodeId = !!value;
        renderModel();
        postStatus(showNodeId ? "已切换为显示节点 ID (如 A, B)" : "已切换为显示节点文本");
        break;
      case "validateDiagram": validateDiagramFromHost(value); break;
      case "setDirection":
        pushHistory();
        model.direction = value || "TD";
        applyModelChange();
        break;
      case "exportSvg": exportSvg(); break;
      case "exportPng": exportPng(); break;
      case "undo": undo(); break;
      case "redo": redo(); break;
    }
  }

  // ---------------- 键盘快捷键 ----------------

  document.addEventListener("keydown", (e) => {
    const ctrlOrCmd = e.ctrlKey || e.metaKey;
    if (ctrlOrCmd && !e.shiftKey && e.key.toLowerCase() === "z") {
      e.preventDefault();
      undo();
    } else if ((ctrlOrCmd && e.key.toLowerCase() === "y") || (ctrlOrCmd && e.shiftKey && e.key.toLowerCase() === "z")) {
      e.preventDefault();
      redo();
    } else if (e.key === "Delete" || e.key === "Del") {
      if (selectedNodeId || selectedEdgeIndex !== null) {
        e.preventDefault();
        deleteSelected();
      }
    }
  });

  // ---------------- 模型 <-> Mermaid 文本 ----------------

  const SHAPE_WRAP = {
    rect: ["[", "]"],
    round: ["(", ")"],
    stadium: ["([", "])"],
    rhombus: ["{", "}"],
    circle: ["((", "))"],
    subroutine: ["[[", "]]"],
  };

  const JUMP_LABEL_RE = /^JUMP\s*[:：]\s*(.*)$/i;

  function parseJumpTarget(label) {
    if (typeof label !== "string") return null;
    const m = JUMP_LABEL_RE.exec(label.trim());
    if (!m) return null;
    return m[1].trim();
  }

  function isJumpNode(node) {
    return !!(node && node.shape === "stadium" && parseJumpTarget(node.label) !== null);
  }

  function formatJumpLabel(target) {
    const raw = String(target == null ? "" : target).trim();
    const stripped = raw.replace(/^JUMP\s*[:：]\s*/i, "").trim();
    return stripped ? `JUMP: ${stripped}` : "";
  }

  function wrapLabel(shape, label) {
    const pair = SHAPE_WRAP[shape] || SHAPE_WRAP.rect;
    return pair[0] + escapeLabel(label) + pair[1];
  }

  function escapeLabel(label) {
    const text = label == null ? "" : String(label);
    return /[\[\]{}()|]/.test(text) ? '"' + text.replace(/"/g, "'") + '"' : text;
  }

  const ARROW_SYNTAX = {
    arrow: "-->",
    line: "---",
    dotted: "-.->",
    thick: "==>",
  };

  /**
   * 优化连线生成顺序：主干优先排序 (Main Trunk First)。
   * 保证主干路径 (从流程起点到终点) 稳定在左侧，分支向右展开。
   * 注意：Dagre (Hierarchical) 与 ELK (Adaptive) 的水平排版方向规则相反：
   * - Dagre 引擎：优先声明的边会排在左侧 (较小 X)，后声明的边排在右侧 (较大 X)；
   * - ELK 引擎：后声明的边会排在左侧 (较小 X)，优先声明的边排在右侧 (较大 X)。
   * 因此针对当前排版模式 renderer 动态调整分支次序，确保菱形/矩形分支的主干始终居左、支路始终居右。
   */
  function sortEdgesForMainTrunkPriority(edges, nodes, renderer) {
    if (!edges || edges.length <= 1) return edges ? edges.slice() : [];

    const inDegree = {};
    const outDegree = {};
    for (const id in nodes) {
      inDegree[id] = 0;
      outDegree[id] = 0;
    }
    for (const e of edges) {
      if (nodes[e.from] && nodes[e.to]) {
        outDegree[e.from] = (outDegree[e.from] || 0) + 1;
        inDegree[e.to] = (inDegree[e.to] || 0) + 1;
      }
    }

    const startNodes = Object.keys(nodes).filter((id) => (inDegree[id] || 0) === 0);
    const endNodes = new Set(Object.keys(nodes).filter((id) => (outDegree[id] || 0) === 0));

    function edgeScore(edge) {
      let score = 0;
      const label = (edge.label || "").toLowerCase();
      // 肯定/主流程标签赋更高优先级（主干路径）
      if (/^(是|yes|true|ok|成功|pass|通过|y|1)$/i.test(label)) score += 50;
      // 否定/异常分支标签赋较低优先级（异常/分支路径）
      if (/^(否|no|false|fail|失败|重试|retry|n|0)$/i.test(label)) score -= 50;

      // 直连非跳转终点节点优先判定为主干；跳转终端节点降权以留在分支右侧
      if (isJumpNode(nodes[edge.to])) score -= 20;
      else if (endNodes.has(edge.to)) score += 30;

      return score;
    }

    const outgoingMap = {};
    for (let i = 0; i < edges.length; i++) {
      const e = edges[i];
      if (!outgoingMap[e.from]) outgoingMap[e.from] = [];
      outgoingMap[e.from].push({ edge: e, index: i });
    }

    for (const fromId in outgoingMap) {
      if (renderer === "elk") {
        // ELK 下后声明的分支排在左侧，因此低分(异常分支)优先声明，高分(主干)后声明 -> 主干排在左侧
        outgoingMap[fromId].sort((a, b) => edgeScore(a.edge) - edgeScore(b.edge));
      } else {
        // Dagre 下先声明的分支排在左侧，因此高分(主干)优先声明 -> 主干排在左侧
        outgoingMap[fromId].sort((a, b) => edgeScore(b.edge) - edgeScore(a.edge));
      }
    }

    const visitedEdges = new Set();
    const sorted = [];

    const visitedNodes = new Set();
    function dfs(currNode) {
      if (!currNode) return;
      visitedNodes.add(currNode);
      const out = outgoingMap[currNode] || [];
      for (const item of out) {
        if (!visitedEdges.has(item.index)) {
          visitedEdges.add(item.index);
          sorted.push(item.edge);
          if (!visitedNodes.has(item.edge.to)) {
            dfs(item.edge.to);
          }
        }
      }
    }

    const startList = startNodes.length > 0 ? startNodes : (edges[0] ? [edges[0].from] : []);
    for (const sn of startList) {
      dfs(sn);
    }

    for (let i = 0; i < edges.length; i++) {
      if (!visitedEdges.has(i)) {
        visitedEdges.add(i);
        sorted.push(edges[i]);
      }
    }

    return sorted;
  }

  function generateMermaid(m, options = {}) {
    const forRender = options.forRender || false;
    const renderer = options.renderer || (layoutMode === "adaptive" ? "elk" : "dagre");
    const lines = ["graph " + (m.direction || "TD")];
    if (!forRender) {
      const compareIds = (left, right) => left.localeCompare(right, "en", { numeric: true });
      lines.push("    %% Node Declarations");
      for (const id of Object.keys(m.nodes).sort(compareIds)) {
        const node = m.nodes[id];
        lines.push(`    ${id}${wrapLabel(node.shape, node.label)}`);
      }
      lines.push("", "    %% Edge Declarations");
      const orderedEdges = m.edges.slice().sort((left, right) =>
        compareIds(left.from, right.from) || compareIds(left.to, right.to));
      for (const edge of orderedEdges) {
        const arrow = ARROW_SYNTAX[edge.arrow] || ARROW_SYNTAX.arrow;
        const label = edge.label ? `|${escapeLabel(edge.label)}|` : "";
        lines.push(`    ${edge.from} ${arrow}${label} ${edge.to}`);
      }
      return lines.join("\n") + "\n";
    }
    const emitted = new Set();

    function nodeToken(id) {
      const n = m.nodes[id];
      if (!n) return id;
      if (emitted.has(id)) return id;
      emitted.add(id);
      let displayLabel = n.label;
      if (forRender && isJumpNode(n)) {
        const target = parseJumpTarget(n.label) || "";
        if (showNodeId) {
          displayLabel = target ? `${n.id} (${target})` : n.id;
        } else if (target) {
          const targetNode = m.nodes[target] || Object.values(m.nodes).find(
            (cand) => !isJumpNode(cand) && cand.id.toLowerCase() === target.toLowerCase()
          );
          displayLabel = (targetNode && !isJumpNode(targetNode) && targetNode.label && targetNode.label !== targetNode.id)
            ? `${targetNode.id} (${targetNode.label})`
            : target;
        } else {
          displayLabel = n.id;
        }
      } else if (forRender && showNodeId) {
        displayLabel = n.id;
      }
      return id + wrapLabel(n.shape, displayLabel);
    }

    const orderedEdges = sortEdgesForMainTrunkPriority(m.edges, m.nodes, renderer);

    for (const edge of orderedEdges) {
      const a = nodeToken(edge.from);
      const b = nodeToken(edge.to);
      const arrow = ARROW_SYNTAX[edge.arrow] || ARROW_SYNTAX.arrow;
      if (edge.label) {
        lines.push(`    ${a} ${arrow}|${escapeLabel(edge.label)}| ${b}`);
      } else {
        lines.push(`    ${a} ${arrow} ${b}`);
      }
    }

    for (const id of Object.keys(m.nodes)) {
      if (!emitted.has(id)) {
        lines.push(`    ${nodeToken(id)}`);
      }
    }

    return lines.join("\n") + "\n";
  }

  const NODE_SHAPE_PATTERNS = [
    { shape: "circle", re: /^([A-Za-z0-9_]+)\(\((.*)\)\)$/ },
    { shape: "subroutine", re: /^([A-Za-z0-9_]+)\[\[(.*)\]\]$/ },
    { shape: "stadium", re: /^([A-Za-z0-9_]+)\(\[(.*)\]\)$/ },
    { shape: "rhombus", re: /^([A-Za-z0-9_]+)\{(.*)\}$/ },
    { shape: "round", re: /^([A-Za-z0-9_]+)\((.*)\)$/ },
    { shape: "rect", re: /^([A-Za-z0-9_]+)\[(.*)\]$/ },
    { shape: "rect", re: /^([A-Za-z0-9_]+)$/ }, // bare id
  ];

  function unquote(text) {
    const t = text.trim();
    if (t.length >= 2 && t.startsWith('"') && t.endsWith('"')) {
      return t.substring(1, t.length - 1);
    }
    return t;
  }

  function parseNodeToken(token, m) {
    const t = token.trim();
    for (const p of NODE_SHAPE_PATTERNS) {
      const match = p.re.exec(t);
      if (match) {
        const id = match[1];
        const hasLabel = match.length > 2 && match[2] !== undefined;
        const existing = m.nodes[id];
        const rawLabel = hasLabel ? unquote(match[2]) : (existing ? existing.label : id);
        const jumpTarget = hasLabel ? parseJumpTarget(rawLabel) : null;
        const shape = jumpTarget !== null
          ? "stadium"
          : (hasLabel ? p.shape : (existing ? existing.shape : "rect"));
        const label = jumpTarget !== null
          ? (jumpTarget ? `JUMP: ${jumpTarget}` : "JUMP:")
          : rawLabel;
        m.nodes[id] = { id, label, shape };
        return id;
      }
    }
    return null;
  }

  const ARROW_TOKEN_RE = /(-\.->|==>|-->|---)(\|([^|]*)\|)?/g;

  function parseMermaid(text) {
    const m = { direction: "TD", nodes: {}, edges: [] };
    const rawLines = text.split(/\r?\n/);

    for (let raw of rawLines) {
      let line = raw.replace(/%%.*$/, "").trim();
      if (!line) continue;

      const header = /^(graph|flowchart)\s+(TD|TB|LR|RL|BT)\b/i.exec(line);
      if (header) {
        m.direction = header[2].toUpperCase() === "TB" ? "TD" : header[2].toUpperCase();
        continue;
      }

      if (/^(classDef|class |style |click |subgraph|end$)/i.test(line)) {
        // v1 暂不支持这些高级语法，忽略但不报错
        continue;
      }

      // 规范化 "A -- 文本 --> B" 形式为 "A -->|文本| B"
      line = line.replace(/--\s+([^-][^\n]*?)\s+-->/g, "-->|$1|");

      ARROW_TOKEN_RE.lastIndex = 0;
      const matches = [...line.matchAll(ARROW_TOKEN_RE)];

      if (matches.length === 0) {
        // 没有箭头，当作独立节点定义
        parseNodeToken(line, m);
        continue;
      }

      let cursor = 0;
      let prevNodeId = null;
      for (const match of matches) {
        const segment = line.substring(cursor, match.index).trim();
        const nodeId = parseNodeToken(segment, m);
        cursor = match.index + match[0].length;

        if (prevNodeId && nodeId) {
          const arrowSymbol = match[1];
          const label = match[3] ? unquote(match[3]) : "";
          const arrowKey = Object.keys(ARROW_SYNTAX).find((k) => ARROW_SYNTAX[k] === arrowSymbol) || "arrow";
          m.edges.push({ from: prevNodeId, to: nodeId, label, arrow: arrowKey });
        } else if (prevNodeId && !nodeId) {
          // 忽略无法识别的片段
        }
        prevNodeId = nodeId;
      }
      // 处理最后一段（最后一个箭头之后的节点）
      const tail = line.substring(cursor).trim();
      if (tail) {
        const nodeId = parseNodeToken(tail, m);
        if (prevNodeId && nodeId) {
          const lastMatch = matches[matches.length - 1];
          const arrowSymbol = lastMatch[1];
          const label = lastMatch[3] ? unquote(lastMatch[3]) : "";
          const arrowKey = Object.keys(ARROW_SYNTAX).find((k) => ARROW_SYNTAX[k] === arrowSymbol) || "arrow";
          m.edges.push({ from: prevNodeId, to: nodeId, label, arrow: arrowKey });
        }
      }
    }

    return m;
  }

  // ---------------- 布局与网格控制 ----------------

  function setPlacementMode(mode) {
    const targetMode = mode === "manual" ? "manual" : "auto";
    if (placementMode === targetMode) return;

    if (targetMode === "auto") {
      customPositions = {};
      placementMode = "auto";
      document.body.classList.remove("mode-manual");
      renderModel();
      postStatus("已切换为 Auto 布局模式（重置节点位置）");
    } else {
      captureCurrentNodePositions();
      placementMode = "manual";
      document.body.classList.add("mode-manual");
      renderModel();
      postStatus("已切换为 Manual 布局模式，可按住节点自由拖拽移动");
    }
  }

  function setLayoutMode(mode) {
    const targetMode = mode === "adaptive" ? "adaptive" : "hierarchical";
    if (layoutMode === targetMode) return;
    layoutMode = targetMode;
    if (placementMode === "auto") {
      customPositions = {};
    }
    renderModel();
    postStatus(layoutMode === "adaptive"
      ? "已切换为 Adaptive 自适应排版模式 (ELK)：根据上下文自适应优化节点与连线"
      : "已切换为 Hierarchical 层级排版模式 (Dagre)：按层级有序排列节点与连线");
  }

  function setShowGrid(enabled) {
    showGrid = !!enabled;
    const container = document.getElementById("diagram-container");
    if (container) {
      if (showGrid) {
        container.classList.add("show-grid");
      } else {
        container.classList.remove("show-grid");
      }
    }
    postStatus(showGrid ? "已开启网格显示" : "已关闭网格显示");
  }

  function setZoom(level) {
    zoomLevel = Math.max(0.2, Math.min(3.0, level));
    applyZoom();
    const text = Math.round(zoomLevel * 100) + "%";
    post("zoomChanged", { level: zoomLevel, text });
    postStatus(`图形缩放比例: ${text}`);
  }

  function zoomIn() {
    setZoom(zoomLevel + 0.15);
  }

  function zoomOut() {
    setZoom(zoomLevel - 0.15);
  }

  function zoomReset() {
    setZoom(1.0);
  }

  function applyZoom() {
    if (diagramEl) {
      diagramEl.style.transform = `scale(${zoomLevel})`;
      diagramEl.style.transformOrigin = "0 0";
    }
  }

  function captureCurrentNodePositions() {
    const svg = diagramEl.querySelector("svg");
    if (!svg) return;
    const nodeEls = svg.querySelectorAll(".node");
    nodeEls.forEach((el, idx) => {
      let nodeId = extractNodeIdFromElementId(el.id);
      if (!nodeId) nodeId = Object.keys(model.nodes)[idx];
      if (!nodeId) return;
      const pos = getNodeTransformPos(el);
      customPositions[nodeId] = pos;
    });
  }

  function getNodeTransformPos(el) {
    const transform = el.getAttribute("transform") || "";
    const m = /translate\(\s*([-\d.]+)\s*[, ]\s*([-\d.]+)\s*\)/.exec(transform);
    if (m) {
      return { x: parseFloat(m[1]), y: parseFloat(m[2]) };
    }
    try {
      const bbox = el.getBBox();
      return { x: bbox.x, y: bbox.y };
    } catch (e) {
      return { x: 0, y: 0 };
    }
  }

  function setNodeTransformPos(el, x, y) {
    el.setAttribute("transform", `translate(${x}, ${y})`);
  }

  function applyCustomNodePositions() {
    const svg = diagramEl.querySelector("svg");
    if (!svg) return;
    const nodeEls = svg.querySelectorAll(".node");
    nodeEls.forEach((el, idx) => {
      let nodeId = extractNodeIdFromElementId(el.id);
      if (!nodeId) nodeId = Object.keys(model.nodes)[idx];
      if (!nodeId) return;

      if (customPositions[nodeId]) {
        setNodeTransformPos(el, customPositions[nodeId].x, customPositions[nodeId].y);
      } else {
        const pos = getNodeTransformPos(el);
        customPositions[nodeId] = pos;
      }
    });
  }

  function getNodeBBoxInSVG(nodeEl, nodeId) {
    try {
      const transformPos = getNodeTransformPos(nodeEl);
      const shapeEl = nodeEl.querySelector("polygon, rect, circle, ellipse, path") || nodeEl;
      const bbox = shapeEl.getBBox();

      let shapeType = "rect";
      if (nodeId && model.nodes[nodeId] && model.nodes[nodeId].shape) {
        shapeType = model.nodes[nodeId].shape;
      }
      const tagName = shapeEl.tagName.toLowerCase();
      if (tagName === "polygon") {
        shapeType = "rhombus";
      } else if (tagName === "circle") {
        shapeType = "circle";
      } else if (tagName === "ellipse") {
        shapeType = "ellipse";
      }

      let cx, cy;
      const svg = diagramEl.querySelector("svg");
      if (svg && typeof shapeEl.getScreenCTM === "function" && typeof svg.getScreenCTM === "function") {
        const shapeCTM = shapeEl.getScreenCTM();
        const svgCTM = svg.getScreenCTM();
        if (shapeCTM && svgCTM && typeof svg.createSVGPoint === "function") {
          const ctmInv = svgCTM.inverse();
          if (ctmInv) {
            const pt = svg.createSVGPoint();
            pt.x = bbox.x + bbox.width / 2;
            pt.y = bbox.y + bbox.height / 2;
            const screenPt = pt.matrixTransform(shapeCTM);
            const svgPt = screenPt.matrixTransform(ctmInv);
            cx = svgPt.x;
            cy = svgPt.y;
          }
        }
      }
      if (cx === undefined || isNaN(cx)) {
        cx = transformPos.x + bbox.x + bbox.width / 2;
        cy = transformPos.y + bbox.y + bbox.height / 2;
      }

      return {
        cx: cx,
        cy: cy,
        width: Math.max(bbox.width, 1),
        height: Math.max(bbox.height, 1),
        shapeType: shapeType
      };
    } catch (e) {
      return null;
    }
  }

  function getIntersectionWithShape(fromInfo, toCenter) {
    const dx = toCenter.x - fromInfo.cx;
    const dy = toCenter.y - fromInfo.cy;
    if (Math.abs(dx) < 0.001 && Math.abs(dy) < 0.001) {
      return { x: fromInfo.cx, y: fromInfo.cy };
    }
    const halfW = fromInfo.width / 2;
    const halfH = fromInfo.height / 2;
    let scale;

    if (fromInfo.shapeType === "rhombus") {
      // 菱形 (选择分支) 边界方程: |x| / halfW + |y| / halfH = 1
      scale = 1 / (Math.abs(dx) / halfW + Math.abs(dy) / halfH);
    } else if (fromInfo.shapeType === "circle" || fromInfo.shapeType === "ellipse") {
      // 圆形 / 椭圆 边界方程: (x/halfW)^2 + (y/halfH)^2 = 1
      scale = 1 / Math.sqrt(Math.pow(dx / halfW, 2) + Math.pow(dy / halfH, 2));
    } else {
      // 矩形 / 圆角矩形 / 胶囊形 标准边界
      const scaleX = halfW / Math.abs(dx);
      const scaleY = halfH / Math.abs(dy);
      scale = Math.min(scaleX, scaleY);
    }

    return {
      x: fromInfo.cx + dx * scale,
      y: fromInfo.cy + dy * scale
    };
  }

  function adjustSVGViewBox() {
    const svg = diagramEl.querySelector("svg");
    if (!svg) return;

    svg.style.maxWidth = "none";
    svg.style.overflow = "visible";

    if (placementMode !== "manual") {
      const viewBoxAttr = svg.getAttribute("viewBox");
      if (viewBoxAttr) {
        const parts = viewBoxAttr.trim().split(/[\s,]+/).map(parseFloat);
        if (parts.length >= 4 && isFinite(parts[2]) && isFinite(parts[3])) {
          const vw = Math.ceil(parts[2]);
          const vh = Math.ceil(parts[3]);
          svg.setAttribute("width", `${vw}`);
          svg.setAttribute("height", `${vh}`);
          svg.style.width = `${vw}px`;
          svg.style.height = `${vh}px`;
          return;
        }
      }
      svg.style.width = "auto";
      svg.style.height = "auto";
      return;
    }

    let minX = Infinity;
    let minY = Infinity;
    let maxX = -Infinity;
    let maxY = -Infinity;

    const nodeEls = svg.querySelectorAll(".node");
    if (nodeEls.length === 0) return;

    nodeEls.forEach((el, idx) => {
      let nodeId = extractNodeIdFromElementId(el.id);
      if (!nodeId) nodeId = Object.keys(model.nodes)[idx];
      const info = getNodeBBoxInSVG(el, nodeId);
      if (info) {
        const halfW = info.width / 2;
        const halfH = info.height / 2;
        minX = Math.min(minX, info.cx - halfW);
        minY = Math.min(minY, info.cy - halfH);
        maxX = Math.max(maxX, info.cx + halfW);
        maxY = Math.max(maxY, info.cy + halfH);
      }
    });

    if (!isFinite(minX)) return;

    const padding = 120;
    const vx = Math.floor(minX - padding);
    const vy = Math.floor(minY - padding);
    const vw = Math.ceil((maxX - minX) + padding * 2);
    const vh = Math.ceil((maxY - minY) + padding * 2);

    svg.setAttribute("viewBox", `${vx} ${vy} ${vw} ${vh}`);
    svg.setAttribute("width", `${vw}`);
    svg.setAttribute("height", `${vh}`);
    svg.style.width = `${vw}px`;
    svg.style.height = `${vh}px`;
  }

  function updateAllEdgePaths() {
    const svg = diagramEl.querySelector("svg");
    if (!svg) return;
    const edgePaths = getEdgePathElements(svg);
    const edgeHits = Array.from(svg.querySelectorAll(".mm-edge-hit"));
    const edgeLabels = getEdgeLabelElements(svg);

    model.edges.forEach((edge, idx) => {
      const fromEl = findNodeElement(edge.from);
      const toEl = findNodeElement(edge.to);
      if (!fromEl || !toEl) return;

      const fromInfo = getNodeBBoxInSVG(fromEl, edge.from);
      const toInfo = getNodeBBoxInSVG(toEl, edge.to);
      if (!fromInfo || !toInfo) return;

      const p1 = getIntersectionWithShape(
        fromInfo,
        { x: toInfo.cx, y: toInfo.cy }
      );
      const p2 = getIntersectionWithShape(
        toInfo,
        { x: fromInfo.cx, y: fromInfo.cy }
      );

      const pathD = `M ${p1.x.toFixed(2)} ${p1.y.toFixed(2)} L ${p2.x.toFixed(2)} ${p2.y.toFixed(2)}`;

      const pathEl = edgePaths.find(el => Number(el.dataset.modelEdgeIndex) === idx);
      if (pathEl) {
        pathEl.setAttribute("d", pathD);
      }

      const hitEl = edgeHits.find(el => Number(el.dataset.modelEdgeIndex) === idx);
      if (hitEl) {
        hitEl.setAttribute("d", pathD);
      }

      const labelEl = edgeLabels.find(el => Number(el.dataset.modelEdgeIndex) === idx);
      if (labelEl) {
        const midX = (p1.x + p2.x) / 2;
        const midY = (p1.y + p2.y) / 2;
        labelEl.setAttribute("transform", `translate(${midX.toFixed(2)}, ${midY.toFixed(2)})`);
      }
    });
  }

  function enableNodeDragging(el, nodeId) {
    el.addEventListener("pointerdown", (e) => {
      if (placementMode !== "manual") return;
      if (connectMode) return;
      if (e.button !== 0) return;

      e.stopPropagation();
      let isDragging = false;
      const startClientX = e.clientX;
      const startClientY = e.clientY;
      const initialPos = getNodeTransformPos(el);

      const onPointerMove = (moveEvt) => {
        const deltaX = (moveEvt.clientX - startClientX) / zoomLevel;
        const deltaY = (moveEvt.clientY - startClientY) / zoomLevel;

        if (!isDragging && (Math.abs(deltaX) > 3 || Math.abs(deltaY) > 3)) {
          isDragging = true;
        }

        if (isDragging) {
          let newX = initialPos.x + deltaX;
          let newY = initialPos.y + deltaY;

          if (showGrid) {
            newX = Math.round(newX / 10) * 10;
            newY = Math.round(newY / 10) * 10;
          }

          setNodeTransformPos(el, newX, newY);
          customPositions[nodeId] = { x: newX, y: newY };
          updateAllEdgePaths();
          adjustSVGViewBox();
        }
      };

      const onPointerUp = () => {
        window.removeEventListener("pointermove", onPointerMove);
        window.removeEventListener("pointerup", onPointerUp);

        if (isDragging) {
          const preventClick = (clickEvt) => {
            clickEvt.stopPropagation();
            clickEvt.preventDefault();
            window.removeEventListener("click", preventClick, true);
          };
          window.addEventListener("click", preventClick, true);
          postStatus(`节点 [${nodeId}] 位置已更新`);
        }
      };

      window.addEventListener("pointermove", onPointerMove);
      window.addEventListener("pointerup", onPointerUp);
    });
  }

  // ---------------- 渲染 ----------------

  async function renderModel() {
    const renderer = layoutMode === "adaptive" ? "elk" : "dagre";
    if (typeof mermaid !== "undefined" && mermaid.initialize) {
      mermaid.initialize({
        startOnLoad: false,
        theme: "default",
        securityLevel: "loose",
        flowchart: { defaultRenderer: renderer }
      });
    }

    const textForRender = generateMermaid(model, { forRender: true });
    const textForHost = generateMermaid(model, { forRender: false });
    const id = "gen-" + (renderCounter++);
    try {
      const result = await mermaid.render(id, textForRender);
      diagramEl.innerHTML = result.svg;
      bindRenderedEdges();
      applyZoom();
      if (placementMode === "manual") {
        applyCustomNodePositions();
        updateAllEdgePaths();
      }
      adjustSVGViewBox();
      attachInteractions();
      return textForHost;
    } catch (err) {
      postError("Mermaid 渲染失败: " + (err && err.message ? err.message : String(err)));
      throw err;
    }
  }

  /** 图形编辑操作触发的模型变更：重新渲染，并把最新代码回传宿主 */
  async function applyModelChange() {
    try {
      const text = await renderModel();
      postCodeUpdated(text);
    } catch (e) {
      // 渲染错误已经上报，这里不再重复处理
    }
  }

  /** 宿主(代码框)触发的加载：只渲染，不回传，避免循环 */
  async function loadFromHost(code) {
    try {
      pushHistory();
      model = parseMermaid(code);
      const loadedModel = model;
      await renderModel();
      postStatus("已从代码渲染图形");
      return loadedModel;
    } catch (e) {
      postError("解析代码失败: " + (e && e.message ? e.message : String(e)));
      return false;
    }
  }

  // ---------------- 交互：选中/连线/重命名/删除 ----------------

  function clearSelectionHighlight() {
    diagramEl.querySelectorAll(".node.mm-selected").forEach((el) => el.classList.remove("mm-selected"));
    diagramEl.querySelectorAll(".flowchart-link.mm-selected").forEach((el) => el.classList.remove("mm-selected"));
  }

  function clearConnectHighlight() {
    diagramEl.querySelectorAll(".node.mm-connect-source").forEach((el) => el.classList.remove("mm-connect-source"));
  }

  function selectNode(nodeId) {
    selectedNodeId = nodeId;
    selectedEdgeIndex = null;
    clearSelectionHighlight();
    const el = findNodeElement(nodeId);
    if (el) el.classList.add("mm-selected");
    postStatus("已选中节点: " + nodeId);
  }

  function selectEdge(index) {
    selectedEdgeIndex = index;
    selectedNodeId = null;
    clearSelectionHighlight();
    const el = findEdgeElement(index);
    if (el) el.classList.add("mm-selected");
    postStatus("已选中连线 #" + index);
  }

  function clearSelection() {
    selectedNodeId = null;
    selectedEdgeIndex = null;
    clearSelectionHighlight();
  }

  function findNodeElement(nodeId) {
    return diagramEl.querySelector(`.node[id$="-${nodeId}-0"], .node[id*="-${nodeId}-"]`);
  }

  /** 获取实际的连线 <path> 元素列表（不含用于扩大点击热区的隐形辅助线）。
   * 支持 Dagre 渲染器的 .edgePaths 容器以及 ELK 渲染器的 .edges.edgePath / .edges 容器。 */
  function getEdgePathElements(svg) {
    svg = svg || diagramEl.querySelector("svg");
    if (!svg) return [];
    const container = svg.querySelector(".edgePaths, .edges.edgePath, .edges");
    if (container) {
      return Array.from(container.children).filter(
        (el) => el.tagName.toLowerCase() === "path" && !el.classList.contains("mm-edge-hit")
      );
    }
    // 兼容其他版本可能的结构
    return Array.from(svg.querySelectorAll(".edgePath path, path.flowchart-link")).filter(
      (el) => !el.classList.contains("mm-edge-hit")
    );
  }

  function getEdgeLabelElements(svg) {
    svg = svg || diagramEl.querySelector("svg");
    if (!svg) return [];
    const container = svg.querySelector(".edgeLabels");
    return container ? Array.from(container.children) : [];
  }

  function findEdgeElement(index) {
    const edges = getEdgePathElements();
    return edges.find(el => Number(el.dataset.modelEdgeIndex) === index) || null;
  }

  function bindRenderedEdges() {
    const renderer = layoutMode === "adaptive" ? "elk" : "dagre";
    const renderedEdges = sortEdgesForMainTrunkPriority(model.edges, model.nodes, renderer);
    const labels = getEdgeLabelElements();
    const occurrences = new Map();
    getEdgePathElements().forEach((el, renderIndex) => {
      const fromClass = Array.from(el.classList).find(name => name.startsWith("LS-"));
      const toClass = Array.from(el.classList).find(name => name.startsWith("LE-"));
      let edge = renderedEdges[renderIndex];
      if (fromClass && toClass) {
        const from = fromClass.slice(3);
        const to = toClass.slice(3);
        const key = `${from}->${to}`;
        const occurrence = occurrences.get(key) || 0;
        occurrences.set(key, occurrence + 1);
        const ordinal = /-(\d+)$/.exec(el.id || "");
        edge = renderedEdges.filter(candidate => candidate.from === from && candidate.to === to)[
          ordinal ? Number(ordinal[1]) : occurrence
        ];
      }
      const modelIndex = model.edges.indexOf(edge);
      el.dataset.modelEdgeIndex = String(modelIndex);
      if (labels[renderIndex]) labels[renderIndex].dataset.modelEdgeIndex = String(modelIndex);
    });
  }

  function extractNodeIdFromElementId(elId) {
    // mermaid v10 典型格式: flowchart-<nodeId>-<index>
    const m = /^flowchart-(.+)-\d+$/.exec(elId || "");
    return m ? m[1] : null;
  }

  function attachInteractions() {
    const svg = diagramEl.querySelector("svg");
    if (!svg) return;

    const nodeEls = svg.querySelectorAll(".node");
    nodeEls.forEach((el, idx) => {
      let nodeId = extractNodeIdFromElementId(el.id);
      if (!nodeId) {
        // 回退：按渲染顺序对应模型节点顺序
        nodeId = Object.keys(model.nodes)[idx];
      }
      if (!nodeId) return;
      el.classList.toggle("mm-jump-node", isJumpNode(model.nodes[nodeId]));
      el.addEventListener("click", (e) => { e.stopPropagation(); onNodeClick(nodeId); });
      el.addEventListener("dblclick", (e) => { e.stopPropagation(); renameNodePrompt(nodeId); });
      enableNodeDragging(el, nodeId);
    });

    const edgeEls = getEdgePathElements(svg);
    edgeEls.forEach((el) => {
      const modelIndex = Number(el.dataset.modelEdgeIndex);
      if (modelIndex < 0 || !Number.isInteger(modelIndex)) return;
      // 连线本身的描边很细，直接点击不易命中，这里叠加一条透明的加粗
      // "热区"线，扩大可点击范围，同时不影响原本的视觉样式。
      const hit = el.cloneNode(false);
      hit.removeAttribute("id");
      hit.removeAttribute("class");
      hit.removeAttribute("marker-end");
      hit.removeAttribute("marker-start");
      hit.setAttribute("class", "mm-edge-hit");
      hit.setAttribute("fill", "none");
      hit.setAttribute("stroke", "transparent");
      hit.setAttribute("stroke-width", "14");
      hit.style.cursor = "pointer";
      el.parentNode.insertBefore(hit, el.nextSibling);

      const onClick = (e) => { e.stopPropagation(); onEdgeClick(modelIndex); };
      const onDbl = (e) => { e.stopPropagation(); renameEdgePrompt(modelIndex); };
      el.addEventListener("click", onClick);
      el.addEventListener("dblclick", onDbl);
      hit.addEventListener("click", onClick);
      hit.addEventListener("dblclick", onDbl);
    });

    // 连线上的文字标签也可以点击选中/双击重命名
    const labelEls = getEdgeLabelElements(svg);
    labelEls.forEach((el) => {
      const modelIndex = Number(el.dataset.modelEdgeIndex);
      if (modelIndex < 0 || !Number.isInteger(modelIndex)) return;
      el.style.cursor = "pointer";
      el.addEventListener("click", (e) => { e.stopPropagation(); onEdgeClick(modelIndex); });
      el.addEventListener("dblclick", (e) => { e.stopPropagation(); renameEdgePrompt(modelIndex); });
    });

    svg.addEventListener("click", () => clearSelection());

    // 还原当前的选中/连接高亮状态
    if (selectedNodeId) {
      const el = findNodeElement(selectedNodeId);
      if (el) el.classList.add("mm-selected");
    }
    if (selectedEdgeIndex !== null) {
      const el = findEdgeElement(selectedEdgeIndex);
      if (el) el.classList.add("mm-selected");
    }
    if (connectMode && connectSource) {
      const el = findNodeElement(connectSource);
      if (el) el.classList.add("mm-connect-source");
    }
  }

  function onNodeClick(nodeId) {
    if (connectMode) {
      if (!connectSource) {
        if (isJumpNode(model.nodes[nodeId])) {
          postStatus("跳转终端节点只能作为连线终点，不能作为连线起点");
          window.alert("【提示】跳转终端节点（JUMP）是分支终点，不能从跳转节点向外连线。");
          return;
        }
        connectSource = nodeId;
        clearConnectHighlight();
        const el = findNodeElement(nodeId);
        if (el) el.classList.add("mm-connect-source");
        postStatus("已选择起点 [" + nodeId + "]，请点击终点节点");
      } else if (connectSource === nodeId) {
        postStatus("起点和终点不能相同，请重新选择终点节点");
      } else {
        const label = window.prompt("连线上的文字说明（可留空）：", "") || "";
        addEdge(connectSource, nodeId, label);
        connectSource = null;
        clearConnectHighlight();
        postStatus("已添加连线，可继续点击新的起点节点，或关闭连接模式");
      }
    } else {
      selectNode(nodeId);
    }
  }

  function onEdgeClick(index) {
    if (!connectMode) selectEdge(index);
  }

  // ---------------- 编辑操作 ----------------

  function nextNodeId() {
    const existing = new Set(Object.keys(model.nodes));
    for (let n = 1; n < 1000; n++) {
      const id = numberToLetters(n);
      if (!existing.has(id)) return id;
    }
    return "N" + Date.now();
  }

  function numberToLetters(n) {
    let s = "";
    while (n > 0) {
      const rem = (n - 1) % 26;
      s = String.fromCharCode(65 + rem) + s;
      n = Math.floor((n - 1) / 26);
    }
    return s;
  }

  function addNodeInteractive() {
    if (window.chrome && window.chrome.webview) {
      post("addNode", { label: "新节点" });
      return;
    }
    const label = window.prompt("请输入节点文字：", "新节点");
    if (label === null) return;
    addNodeWithLabel(label);
  }

  function nextJumpNodeId() {
    const existing = new Set(Object.keys(model.nodes));
    for (let n = 1; n < 1000; n++) {
      const id = `J${n}`;
      if (!existing.has(id)) return id;
    }
    return "J" + Date.now();
  }

  function buildJumpTargetHint() {
    const candidates = Object.values(model.nodes)
      .filter((n) => !isJumpNode(n))
      .map((n) => `${n.id}(${n.label})`);
    if (candidates.length === 0) {
      return "\n常用目标：N000（初始步）、N999（结束步）或流程中的节点ID";
    }
    const preview = candidates.slice(0, 8).join(", ") + (candidates.length > 8 ? " ..." : "");
    return `\n可选目标：N000(初始步), N999(结束步), ${preview}`;
  }

  function normalizeJumpTargetInput(targetInput) {
    const raw = String(targetInput == null ? "" : targetInput).trim();
    const stripped = raw.replace(/^JUMP\s*[:：]\s*/i, "").trim();
    if (!stripped) {
      return { ok: false, error: "跳转目标不能为空，请输入目标步名（如 N000）或节点 UniqueId（如 D）。" };
    }
    if (/^n\d{3}$/i.test(stripped)) {
      return { ok: true, target: stripped.toUpperCase() };
    }

    const nonJumpNodes = Object.values(model.nodes).filter((n) => !isJumpNode(n));
    const lower = stripped.toLowerCase();

    // 1. Exact UniqueId match
    const exactIdNode = nonJumpNodes.find((n) => n.id.toLowerCase() === lower);
    if (exactIdNode) {
      return { ok: true, target: exactIdNode.id };
    }

    // 2. Support "UniqueId(Label)" format copied from hint
    const parenMatch = /^([A-Za-z0-9_]+)\s*\(.*\)$/.exec(stripped);
    if (parenMatch) {
      const prefixLower = parenMatch[1].toLowerCase();
      const prefixNode = nonJumpNodes.find((n) => n.id.toLowerCase() === prefixLower);
      if (prefixNode) {
        return { ok: true, target: prefixNode.id };
      }
    }

    // 3. Label match: auto-bind to UniqueId if unique, reject if ambiguous
    const labelMatches = nonJumpNodes.filter((n) => String(n.label || "").trim().toLowerCase() === lower);
    if (labelMatches.length === 1) {
      return { ok: true, target: labelMatches[0].id };
    }
    if (labelMatches.length > 1) {
      const ids = labelMatches.map((n) => n.id).join("、");
      return {
        ok: false,
        error: `存在多个名为 '${stripped}' 的节点（${ids}），请输入节点 UniqueId（例如 ${labelMatches[0].id}）以明确绑定跳转目标。`
      };
    }

    return { ok: true, target: stripped };
  }

  let jumpDialogState = null;

  function ensureJumpTargetDialog() {
    let backdrop = document.getElementById("mm-jump-dialog");
    if (backdrop) return backdrop;

    backdrop = document.createElement("div");
    backdrop.id = "mm-jump-dialog";
    backdrop.className = "mm-modal-backdrop hidden";
    backdrop.innerHTML = `
      <div class="mm-modal-dialog" role="dialog" aria-modal="true" aria-labelledby="mm-jump-dialog-title">
        <h3 id="mm-jump-dialog-title" class="mm-modal-title">选择跳转目标</h3>
        <label for="mm-jump-target-select" class="mm-modal-label">跳转目标（绑定节点 UniqueId 或步号）：</label>
        <select id="mm-jump-target-select" class="mm-modal-select"></select>
        <div class="mm-modal-actions">
          <button type="button" id="mm-jump-dialog-cancel" class="mm-modal-btn">取消</button>
          <button type="button" id="mm-jump-dialog-confirm" class="mm-modal-btn mm-modal-btn-primary">确定</button>
        </div>
      </div>
    `;
    document.body.appendChild(backdrop);

    const selectEl = backdrop.querySelector("#mm-jump-target-select");
    const cancelBtn = backdrop.querySelector("#mm-jump-dialog-cancel");
    const confirmBtn = backdrop.querySelector("#mm-jump-dialog-confirm");

    function closeDialog() {
      backdrop.classList.add("hidden");
      jumpDialogState = null;
    }

    function confirmDialog() {
      const state = jumpDialogState;
      const value = selectEl.value;
      closeDialog();
      if (state && typeof state.onConfirm === "function" && value) {
        state.onConfirm(value);
      }
    }

    cancelBtn.addEventListener("click", closeDialog);
    confirmBtn.addEventListener("click", confirmDialog);
    backdrop.addEventListener("click", (e) => {
      if (e.target === backdrop) closeDialog();
    });
    backdrop.addEventListener("keydown", (e) => {
      if (e.key === "Escape") {
        e.preventDefault();
        closeDialog();
      } else if (e.key === "Enter") {
        e.preventDefault();
        confirmDialog();
      }
    });

    return backdrop;
  }

  function openJumpTargetDialog({ title, currentTarget, onConfirm }) {
    const backdrop = ensureJumpTargetDialog();
    const titleEl = backdrop.querySelector("#mm-jump-dialog-title");
    const selectEl = backdrop.querySelector("#mm-jump-target-select");

    titleEl.textContent = title || "选择跳转目标";
    selectEl.innerHTML = "";

    const stepGroup = document.createElement("optgroup");
    stepGroup.label = "常用步号";
    [
      { value: "N000", text: "N000 (初始步)" },
      { value: "N999", text: "N999 (结束步)" }
    ].forEach((item) => {
      const opt = document.createElement("option");
      opt.value = item.value;
      opt.textContent = item.text;
      stepGroup.appendChild(opt);
    });
    selectEl.appendChild(stepGroup);

    const nonJumpNodes = Object.values(model.nodes)
      .filter((n) => !isJumpNode(n))
      .sort((a, b) => a.id.localeCompare(b.id, undefined, { numeric: true, sensitivity: "base" }));

    if (nonJumpNodes.length > 0) {
      const nodeGroup = document.createElement("optgroup");
      nodeGroup.label = "流程节点 (UniqueId)";
      nonJumpNodes.forEach((n) => {
        const opt = document.createElement("option");
        opt.value = n.id;
        opt.textContent = n.label && n.label !== n.id ? `${n.id} (${n.label})` : n.id;
        nodeGroup.appendChild(opt);
      });
      selectEl.appendChild(nodeGroup);
    }

    // 确定初始选中项（优先匹配 UniqueId，其次唯一 Label）
    let initialValue = "N000";
    if (currentTarget) {
      const normalized = normalizeJumpTargetInput(currentTarget);
      const candidate = normalized.ok ? normalized.target : String(currentTarget).trim();
      const matchedOpt = Array.from(selectEl.options).find(
        (opt) => opt.value.toLowerCase() === candidate.toLowerCase()
      );
      if (matchedOpt) {
        initialValue = matchedOpt.value;
      } else if (candidate) {
        const customOpt = document.createElement("option");
        customOpt.value = candidate;
        customOpt.textContent = `${candidate} (当前值)`;
        selectEl.insertBefore(customOpt, selectEl.firstChild);
        initialValue = candidate;
      }
    }
    selectEl.value = initialValue;

    jumpDialogState = { onConfirm };
    backdrop.classList.remove("hidden");
    selectEl.focus();
  }

  function addJumpNodeInteractive() {
    openJumpTargetDialog({
      title: "添加跳转终端",
      currentTarget: "N000",
      onConfirm: (selectedTarget) => addJumpNodeWithTarget(selectedTarget)
    });
  }

  function addJumpNodeWithTarget(targetInput) {
    const normalized = normalizeJumpTargetInput(targetInput);
    if (!normalized.ok) {
      window.alert(`【提示】${normalized.error}`);
      postError(`添加跳转节点失败：${normalized.error}`);
      return;
    }

    const jumpLabel = formatJumpLabel(normalized.target);
    const id = nextJumpNodeId();
    pushHistory();
    model.nodes[id] = { id, label: jumpLabel, shape: "stadium" };
    selectedNodeId = id;
    selectedEdgeIndex = null;
    applyModelChange();
    postStatus(`已添加跳转终端节点 [${id}] (${jumpLabel})，可使用连接模式从分支连向它`);
  }

  function addNodeWithLabel(label) {
    if (typeof label !== "string") return;
    const jumpTarget = parseJumpTarget(label);
    if (jumpTarget !== null) {
      addJumpNodeWithTarget(jumpTarget || "N000");
      return;
    }

    const shapeInput = window.chrome && window.chrome.webview ? "rect" : window.prompt(
      "请输入节点形状（rect矩形 / round圆角 / stadium胶囊 / rhombus菱形判断 / circle圆形 / subroutine子程序），留空默认 rect：",
      "rect"
    );
    if (shapeInput === null) return;
    const shape = SHAPE_WRAP[shapeInput.trim()] ? shapeInput.trim() : "rect";

    const id = nextNodeId();
    pushHistory();
    model.nodes[id] = { id, label: label || id, shape };
    applyModelChange();
  }

  function hasEdgeBetween(id1, id2) {
    return model.edges.some(
      (e) => (e.from === id1 && e.to === id2) || (e.from === id2 && e.to === id1)
    );
  }

  function isSplitNode(id, outDegreeMap) {
    return (outDegreeMap[id] || 0) > 1;
  }

  function isJoinNode(id, inDegreeMap) {
    return (inDegreeMap[id] || 0) > 1;
  }

  /**
   * 追踪节点所在的分支上下文 (所属分支起点->分支入口节点)
   * 若节点本身是分支开始节点或分支汇合节点，返回 null（不受分支约束限制）
   */
  function getBranchContext(nodeId, m, inDegreeMap, outDegreeMap) {
    if (isSplitNode(nodeId, outDegreeMap) || isJoinNode(nodeId, inDegreeMap)) {
      return null;
    }
    let curr = nodeId;
    const visited = new Set([curr]);

    while (curr) {
      const incoming = m.edges.filter((e) => e.to === curr);
      if (incoming.length !== 1) {
        break;
      }
      const parentId = incoming[0].from;
      if (visited.has(parentId)) break;
      visited.add(parentId);

      if (isSplitNode(parentId, outDegreeMap)) {
        return `${parentId}->${curr}`;
      }
      curr = parentId;
    }

    return null;
  }

  /**
   * 校验边 fromId -> toId 是否存在跨分支连线违规
   */
  function checkCrossBranchViolation(fromId, toId, m) {
    const inDegree = {};
    const outDegree = {};
    for (const id in m.nodes) {
      inDegree[id] = 0;
      outDegree[id] = 0;
    }
    for (const edge of m.edges) {
      if (m.nodes[edge.from] && m.nodes[edge.to]) {
        outDegree[edge.from] = (outDegree[edge.from] || 0) + 1;
        inDegree[edge.to] = (inDegree[edge.to] || 0) + 1;
      }
    }

    // 1. 分支开始节点 (outDegree > 1) 和分支汇合节点 (inDegree > 1) 豁免
    if (isSplitNode(fromId, outDegree) || isJoinNode(fromId, inDegree)) return null;
    if (isSplitNode(toId, outDegree) || isJoinNode(toId, inDegree)) return null;

    // 2. 尚处于孤立状态的新接入节点豁免（避免阻止向分支中延伸节点）
    const fromIsolated = (inDegree[fromId] || 0) === 0 && (outDegree[fromId] || 0) === 0;
    const toIsolated = (inDegree[toId] || 0) === 0 && (outDegree[toId] || 0) === 0;
    if (fromIsolated || toIsolated) return null;

    const bFrom = getBranchContext(fromId, m, inDegree, outDegree);
    const bTo = getBranchContext(toId, m, inDegree, outDegree);

    // 3. 只要起点或终点处于分支结构中，且两者的分支上下文不同，即构成跨分支违规
    if (bFrom || bTo) {
      if (bFrom !== bTo) {
        const fromNode = m.nodes[fromId];
        const toNode = m.nodes[toId];
        return {
          fromId,
          fromLabel: (fromNode && fromNode.label) || fromId,
          toId,
          toLabel: (toNode && toNode.label) || toId,
          bFrom,
          bTo
        };
      }
    }

    return null;
  }

  function addEdge(fromId, toId, label) {
    if (isJumpNode(model.nodes[fromId])) {
      const warnMsg = `【报警提示】无法建立连线：跳转终端节点 [${fromId}] 只能作为分支终点，不能向外连线！`;
      window.alert(warnMsg);
      postError(`添加连线失败：跳转终端节点 [${fromId}] 不能向外连线`);
      return false;
    }

    if (hasEdgeBetween(fromId, toId)) {
      const fromName = model.nodes[fromId] ? model.nodes[fromId].label || fromId : fromId;
      const toName = model.nodes[toId] ? model.nodes[toId].label || toId : toId;
      const warnMsg = `【报警提示】无法建立连线：节点 [${fromName}] 与 [${toName}] 之间已经存在连线！任意两个节点之间最多只能有一条连线。`;
      window.alert(warnMsg);
      postError(`添加连线失败：节点 [${fromId}] 与 [${toId}] 之间已存在连线`);
      return false;
    }

    pushHistory();
    model.edges.push({ from: fromId, to: toId, label: label || "", arrow: "arrow" });
    applyModelChange();
    return true;
  }

  function renameNodePrompt(nodeId) {
    const n = model.nodes[nodeId];
    if (!n) return;
    if (isJumpNode(n)) {
      const currentTarget = parseJumpTarget(n.label) || "N000";
      openJumpTargetDialog({
        title: `修改跳转终端 [${nodeId}] 的目标`,
        currentTarget,
        onConfirm: (selectedTarget) => {
          const normalized = normalizeJumpTargetInput(selectedTarget);
          if (!normalized.ok) {
            window.alert(`【提示】${normalized.error}`);
            return;
          }
          renameNode(nodeId, formatJumpLabel(normalized.target));
        }
      });
      return;
    }
    if (window.chrome && window.chrome.webview) {
      post("renameNode", { nodeId, label: n.label });
      return;
    }
    const label = window.prompt("修改节点文字：", n.label);
    if (label === null) return;
    renameNode(nodeId, label);
  }

  function renameNode(nodeId, label) {
    const node = model.nodes[nodeId];
    if (!node || typeof label !== "string") return;
    const jumpTarget = parseJumpTarget(label);
    let nextLabel = label;
    let nextShape = node.shape;
    if (jumpTarget !== null) {
      nextLabel = jumpTarget ? `JUMP: ${jumpTarget}` : "JUMP:";
      nextShape = "stadium";
    } else if (isJumpNode(node)) {
      nextShape = "rect";
    }
    if (node.label === nextLabel && node.shape === nextShape) return;
    pushHistory();
    node.label = nextLabel;
    node.shape = nextShape;
    selectedNodeId = nodeId;
    applyModelChange();
  }

  function renameEdgePrompt(index) {
    const edge = model.edges[index];
    if (!edge) return;
    const label = window.prompt("修改连线文字：", edge.label || "");
    if (label === null) return;
    pushHistory();
    edge.label = label;
    selectedEdgeIndex = index;
    applyModelChange();
  }

  function renameSelectedInteractive() {
    if (selectedNodeId) renameNodePrompt(selectedNodeId);
    else if (selectedEdgeIndex !== null) renameEdgePrompt(selectedEdgeIndex);
    else postStatus("请先选中一个节点或连线");
  }

  function deleteSelected() {
    if (selectedNodeId) {
      const id = selectedNodeId;
      pushHistory();
      delete model.nodes[id];
      model.edges = model.edges.filter((e) => e.from !== id && e.to !== id);
      clearSelection();
      applyModelChange();
    } else if (selectedEdgeIndex !== null) {
      pushHistory();
      model.edges.splice(selectedEdgeIndex, 1);
      clearSelection();
      applyModelChange();
    } else {
      postStatus("请先选中一个节点或连线再删除");
    }
  }

  /**
   * 全图编译检查：检索整个 Mermaid 图，检查是否符合规范：
   * 1. 任意节点不能同时作为分支开始节点（出度 > 1）和分支汇合节点（入度 > 1）；
   * 2. 矩形 [rect] (并行分支) 结构中，任意支路中间必须包含处理节点，不能直接连接；
   * 3. 选择分支节点（菱形 {}）出度必须 > 1（至少 2 个分支出口）；
   * 4. 图中只能有一套流程，即只能有一组开始节点（入度=0）和结束节点（出度=0），且全图连通；
   * 5. 任意两个节点之间最多只能有一条连线，不允许重复连线。
   * @param {boolean} showAlert 是否弹窗显示检查结果
   * @returns {boolean} 检查是否通过
   */
  async function validateDiagramFromHost(value) {
    const requestId = value && value.requestId;
    try {
      if (value && typeof value.code === "string") {
        const loadedModel = await loadFromHost(value.code);
        if (!loadedModel || loadedModel !== model) {
          post("validationResult", { requestId, success: false, message: "Mermaid 源码解析或渲染失败，或检查期间图形已改变，请重试。" });
          return;
        }
      }
      validateDiagram(!requestId, requestId);
    } catch (error) {
      post("validationResult", { requestId, success: false, message: "编译检查异常: " + String(error) });
    }
  }

  function validateDiagram(showAlert = true, requestId = null) {
    function complete(success, message) {
      post("validationResult", { requestId, success, message });
      return success;
    }
    const nodeIds = Object.keys(model.nodes);
    if (nodeIds.length === 0) {
      if (showAlert) window.alert("【编译检查】图中没有任何节点。");
      postStatus("编译检查：画布无节点");
      return complete(false, "编译检查失败：图中没有任何节点。");
    }

    const inDegree = {};
    const outDegree = {};
    for (const id of nodeIds) {
      inDegree[id] = 0;
      outDegree[id] = 0;
    }
    for (const edge of model.edges) {
      if (model.nodes[edge.from] && model.nodes[edge.to]) {
        outDegree[edge.from] = (outDegree[edge.from] || 0) + 1;
        inDegree[edge.to] = (inDegree[edge.to] || 0) + 1;
      }
    }

    // 规则 1：任意节点不能同时作为分支开始节点（出度 > 1）和分支汇合节点（入度 > 1）
    const dualRoleViolations = [];
    for (const id of nodeIds) {
      const inDeg = inDegree[id] || 0;
      const outDeg = outDegree[id] || 0;
      if (inDeg > 1 && outDeg > 1) {
        const n = model.nodes[id];
        dualRoleViolations.push({
          id,
          label: (n && n.label) || id,
          inDegree: inDeg,
          outDegree: outDeg
        });
      }
    }

    // 规则 2：矩形 [rect] (并行分支) 结构中，任意支路中间必须包含处理节点，不能直接连接
    const directBranchViolations = [];
    const visitedEdge = new Set();
    for (const edge of model.edges) {
      const fromNode = model.nodes[edge.from];
      const toNode = model.nodes[edge.to];
      if (!fromNode || !toNode) continue;

      if (fromNode.shape === "rect" && toNode.shape === "rect") {
        if ((outDegree[edge.from] || 0) > 1 && (inDegree[edge.to] || 0) > 1) {
          const key = `${edge.from}->${edge.to}`;
          if (!visitedEdge.has(key)) {
            visitedEdge.add(key);
            directBranchViolations.push({
              fromId: edge.from,
              fromLabel: fromNode.label || edge.from,
              toId: edge.to,
              toLabel: toNode.label || edge.to
            });
          }
        }
      }
    }

    // 规则 3：如果某个节点是选择分支（rhombus 菱形），出度必须 > 1
    const rhombusOutDegreeViolations = [];
    for (const id of nodeIds) {
      const n = model.nodes[id];
      if (n && n.shape === "rhombus") {
        const outDeg = outDegree[id] || 0;
        if (outDeg <= 1) {
          rhombusOutDegreeViolations.push({
            id,
            label: n.label || id,
            outDegree: outDeg
          });
        }
      }
    }

    // 规则 4：整图只能有一套流程（唯一开始节点，唯一结束节点或全部以跳转终端结束，全图连通）
    const singleFlowViolations = [];
    const jumpNodeIds = nodeIds.filter((id) => isJumpNode(model.nodes[id]));
    const jumpNodeSet = new Set(jumpNodeIds);
    const startNodes = nodeIds.filter((id) => !jumpNodeSet.has(id) && (inDegree[id] || 0) === 0);
    const endNodes = nodeIds.filter((id) => !jumpNodeSet.has(id) && (outDegree[id] || 0) === 0);

    if (startNodes.length > 1) {
      const names = startNodes.map((id) => `[${model.nodes[id].label || id}] (${id})`).join("、");
      singleFlowViolations.push(`存在 ${startNodes.length} 个流程开始节点（入度为 0）：${names}。整图只能有一个开始节点。`);
    } else if (startNodes.length === 0) {
      singleFlowViolations.push("未发现流程开始节点（没有入度为 0 的节点，可能存在环路或全连通环）。");
    }

    if (endNodes.length > 1) {
      const names = endNodes.map((id) => `[${model.nodes[id].label || id}] (${id})`).join("、");
      singleFlowViolations.push(`存在 ${endNodes.length} 个流程结束节点（出度为 0）：${names}。整图只能有一个非跳转结束节点。`);
    } else if (endNodes.length === 0 && jumpNodeIds.length === 0) {
      singleFlowViolations.push("未发现流程结束节点（没有出度为 0 的节点或跳转终端节点，可能存在环路或全连通环）。");
    }

    // 连通分量检查（无向图 BFS）
    const adj = {};
    for (const id of nodeIds) adj[id] = [];
    for (const edge of model.edges) {
      if (model.nodes[edge.from] && model.nodes[edge.to]) {
        adj[edge.from].push(edge.to);
        adj[edge.to].push(edge.from);
      }
    }

    const visitedNode = new Set();
    let componentsCount = 0;
    for (const id of nodeIds) {
      if (!visitedNode.has(id)) {
        componentsCount++;
        const queue = [id];
        visitedNode.add(id);
        while (queue.length > 0) {
          const curr = queue.shift();
          for (const neighbor of adj[curr]) {
            if (!visitedNode.has(neighbor)) {
              visitedNode.add(neighbor);
              queue.push(neighbor);
            }
          }
        }
      }
    }

    if (componentsCount > 1) {
      singleFlowViolations.push(`图中存在 ${componentsCount} 个相互分离的独立流程图。整图只能有一套流程。`);
    }

    // 规则 5：任意两个节点之间最多只能有一条连线（重复连线校验）
    const pairEdgeCounts = {};
    for (const edge of model.edges) {
      if (model.nodes[edge.from] && model.nodes[edge.to]) {
        const u = edge.from;
        const v = edge.to;
        const pairKey = u < v ? `${u}<->${v}` : `${v}<->${u}`;
        if (!pairEdgeCounts[pairKey]) {
          pairEdgeCounts[pairKey] = { u, v, count: 0 };
        }
        pairEdgeCounts[pairKey].count++;
      }
    }

    const duplicateEdgeViolations = [];
    for (const pairKey in pairEdgeCounts) {
      const item = pairEdgeCounts[pairKey];
      if (item.count > 1) {
        const nodeU = model.nodes[item.u];
        const nodeV = model.nodes[item.v];
        const labelU = (nodeU && nodeU.label) || item.u;
        const labelV = (nodeV && nodeV.label) || item.v;
        duplicateEdgeViolations.push({
          nodeUId: item.u,
          nodeULabel: labelU,
          nodeVId: item.v,
          nodeVLabel: labelV,
          count: item.count
        });
      }
    }

    // 规则 6：任何在分支上的节点，不能连线到另一分支的节点上(分支开始/汇合节点除外)
    const crossBranchViolations = [];
    const visitedCrossPair = new Set();
    for (const edge of model.edges) {
      if (model.nodes[edge.from] && model.nodes[edge.to]) {
        const err = checkCrossBranchViolation(edge.from, edge.to, model);
        if (err) {
          const key = `${edge.from}->${edge.to}`;
          if (!visitedCrossPair.has(key)) {
            visitedCrossPair.add(key);
            crossBranchViolations.push(err);
          }
        }
      }
    }

    // 规则 7：跳转终端节点 ([JUMP: 目标]) 规范校验
    const jumpNodeViolations = [];
    const nonJumpIdsLower = new Map();
    const nonJumpLabelsLower = new Map();
    for (const id of nodeIds) {
      const n = model.nodes[id];
      if (!n || jumpNodeSet.has(id)) continue;
      nonJumpIdsLower.set(id.toLowerCase(), id);
      if (n.label) {
        const lbl = String(n.label).trim().toLowerCase();
        if (!nonJumpLabelsLower.has(lbl)) nonJumpLabelsLower.set(lbl, []);
        nonJumpLabelsLower.get(lbl).push(id);
      }
    }

    for (const id of jumpNodeIds) {
      const n = model.nodes[id];
      if ((inDegree[id] || 0) === 0) {
        jumpNodeViolations.push(`跳转终端节点 [${n.label}] (${id}) 没有上游连线接入（入度为 0）。`);
      }
      if ((outDegree[id] || 0) > 0) {
        jumpNodeViolations.push(`跳转终端节点 [${n.label}] (${id}) 是分支终点，不能向其他节点连线（当前出度为 ${outDegree[id]}）。`);
      }

      const target = parseJumpTarget(n.label);
      if (!target) {
        jumpNodeViolations.push(`跳转终端节点 (${id}) 未指定跳转目标，格式应为 ${id}([JUMP: 目标])。`);
      } else if (jumpNodeSet.has(target) || jumpNodeIds.some((jid) => jid.toLowerCase() === target.toLowerCase())) {
        jumpNodeViolations.push(`跳转终端节点 (${id}) 的目标 '${target}' 不能是另一个跳转节点。`);
      } else {
        const lower = target.toLowerCase();
        const isValidStep = /^n\d{3}$/i.test(target);
        const isUniqueIdMatch = nonJumpIdsLower.has(lower);
        const labelMatches = nonJumpLabelsLower.get(lower) || [];
        if (!isValidStep && !isUniqueIdMatch) {
          if (labelMatches.length > 1) {
            jumpNodeViolations.push(`跳转终端节点 (${id}) 的目标 '${target}' 匹配到多个重名节点（${labelMatches.join("、")}），请改为绑定节点 UniqueId（如 ${id}([JUMP: ${labelMatches[0]}])）。`);
          } else if (labelMatches.length === 0) {
            jumpNodeViolations.push(`跳转终端节点 (${id}) 的目标 '${target}' 未在图中找到（推荐填写节点 UniqueId，或 N000、N999）。`);
          }
        }
      }
    }

    // 并行分支起点 (rect 且出度 > 1) 的直接支路不能指向跳转终端节点
    for (const edge of model.edges) {
      const fromNode = model.nodes[edge.from];
      if (fromNode && fromNode.shape === "rect" && (outDegree[edge.from] || 0) > 1 && jumpNodeSet.has(edge.to)) {
        jumpNodeViolations.push(`并行分支 [${fromNode.label || edge.from}] (${edge.from}) 不能直接连线到跳转终端 (${edge.to})，并行支路必须经处理节点后汇合。`);
      }
    }

    const totalViolations =
      dualRoleViolations.length +
      directBranchViolations.length +
      rhombusOutDegreeViolations.length +
      singleFlowViolations.length +
      duplicateEdgeViolations.length +
      crossBranchViolations.length +
      jumpNodeViolations.length;

    if (totalViolations > 0) {
      const msgSections = ["【编译检查失败】发现以下结构规范问题：\n"];

      if (dualRoleViolations.length > 0) {
        msgSections.push(`一、兼任分支开始与汇合节点违规（共 ${dualRoleViolations.length} 处）：`);
        dualRoleViolations.forEach((v, i) => {
          msgSections.push(`  ${i + 1}. 节点 [${v.label}] (${v.id})：入度 ${v.inDegree}（分支汇合），出度 ${v.outDegree}（分支开始）`);
        });
        msgSections.push("");
      }

      if (directBranchViolations.length > 0) {
        msgSections.push(`二、空的并行分支支路违规（共 ${directBranchViolations.length} 处）：`);
        directBranchViolations.forEach((v, i) => {
          msgSections.push(`  ${i + 1}. 并行分支起点 [${v.fromLabel}] (${v.fromId}) ➔ 合流节点 [${v.toLabel}] (${v.toId}) 直连，中间缺少节点`);
        });
        msgSections.push("");
      }

      if (rhombusOutDegreeViolations.length > 0) {
        msgSections.push(`三、选择分支出度不足违规（共 ${rhombusOutDegreeViolations.length} 处）：`);
        rhombusOutDegreeViolations.forEach((v, i) => {
          msgSections.push(`  ${i + 1}. 选择分支节点 [${v.label}] (${v.id})：当前出度为 ${v.outDegree}，选择分支必须包含至少 2 个出口分支（出度 > 1）`);
        });
        msgSections.push("");
      }

      if (singleFlowViolations.length > 0) {
        msgSections.push(`四、非单一流程规范违规：`);
        singleFlowViolations.forEach((v, i) => {
          msgSections.push(`  ${i + 1}. ${v}`);
        });
        msgSections.push("");
      }

      if (duplicateEdgeViolations.length > 0) {
        msgSections.push(`五、节点对重复连线违规（共 ${duplicateEdgeViolations.length} 处）：`);
        duplicateEdgeViolations.forEach((v, i) => {
          msgSections.push(`  ${i + 1}. 节点 [${v.nodeULabel}] (${v.nodeUId}) 无法与 节点 [${v.nodeVLabel}] (${v.nodeVId}) 建立多条连线：当前已存在 ${v.count} 条连线`);
        });
        msgSections.push("");
      }

      if (crossBranchViolations.length > 0) {
        msgSections.push(`六、非法跨分支连线违规（共 ${crossBranchViolations.length} 处）：`);
        crossBranchViolations.forEach((v, i) => {
          msgSections.push(`  ${i + 1}. 分支节点 [${v.fromLabel}] (${v.fromId}) ➔ 另一分支节点 [${v.toLabel}] (${v.toId}) 存在非法跨分支连线（分支开始/汇合节点除外）`);
        });
        msgSections.push("");
      }

      if (jumpNodeViolations.length > 0) {
        msgSections.push(`七、跳转终端节点规范违规（共 ${jumpNodeViolations.length} 处）：`);
        jumpNodeViolations.forEach((v, i) => {
          msgSections.push(`  ${i + 1}. ${v}`);
        });
        msgSections.push("");
      }

      msgSections.push("【架构规范要求】：");
      msgSections.push("1. 任意节点不能同时作为分支开始节点（出度 > 1）和分支汇合节点（入度 > 1）；");
      msgSections.push("2. 矩形 [并行分支] 结构中，任意支路中间必须包含处理节点，不能为空；");
      msgSections.push("3. 菱形 {选择分支} 节点出度必须大于 1（必须有至少两个条件出口）；");
      msgSections.push("4. 整图只能包含一套完整的流程（唯一开始节点、唯一非跳转结束节点或分支均以跳转终端结束，且无分离子流程）；");
      msgSections.push("5. 任意两个节点之间最多只能有一条连线；");
      msgSections.push("6. 任何在分支上的节点，不能连线到另一分支的节点上（分支开始/汇合节点除外）；");
      msgSections.push("7. 跳转终端节点 J([JUMP: 目标]) 须有上游连线、不能向外连线，且目标须有效。");

      const errorMsg = msgSections.join("\n");
      if (showAlert) {
        window.alert(errorMsg);
      }
      postError(`编译检查失败：发现 ${totalViolations} 处违规问题`);
      return complete(false, errorMsg);
    } else {
      const successMsg = "【编译检查通过】Mermaid 图结构规范，所有 7 项规则检查均已通过！";
      if (showAlert) {
        window.alert(successMsg);
      }
      postStatus("编译检查通过：图结构完全规范");
      return complete(true, successMsg);
    }
  }

  /**
   * 检查指定节点在并行分支结构中是否存在直连边（即矩形并行分支起点直接连接矩形合流节点，中间无节点）。
   */
  function checkDirectBranchForNode(nodeId) {
    const inDegree = {};
    const outDegree = {};
    for (const id in model.nodes) {
      inDegree[id] = 0;
      outDegree[id] = 0;
    }
    for (const edge of model.edges) {
      outDegree[edge.from] = (outDegree[edge.from] || 0) + 1;
      inDegree[edge.to] = (inDegree[edge.to] || 0) + 1;
    }

    // 1. 如果当前节点是并行分支起点 (outDegree > 1)
    if (outDegree[nodeId] > 1) {
      for (const edge of model.edges) {
        if (edge.from === nodeId) {
          const targetId = edge.to;
          const targetNode = model.nodes[targetId];
          // 仅当目标合流节点也是 rect 矩形且入度 > 1 时，才算违规直连
          if (targetNode && targetNode.shape === "rect" && inDegree[targetId] > 1) {
            return {
              hasDirect: true,
              splitNode: nodeId,
              joinNode: targetId
            };
          }
        }
      }
    }

    // 2. 如果当前节点是并行合流节点 (inDegree > 1)
    if (inDegree[nodeId] > 1) {
      for (const edge of model.edges) {
        if (edge.to === nodeId) {
          const sourceId = edge.from;
          const sourceNode = model.nodes[sourceId];
          // 仅当来源分支起点也是 rect 矩形且出度 > 1 时，才算违规直连
          if (sourceNode && sourceNode.shape === "rect" && outDegree[sourceId] > 1) {
            return {
              hasDirect: true,
              splitNode: sourceId,
              joinNode: nodeId
            };
          }
        }
      }
    }

    return { hasDirect: false };
  }

  function toggleNodeType(targetShape) {
    if (!selectedNodeId) {
      postStatus("请先选中要切换类型的节点");
      return;
    }
    const n = model.nodes[selectedNodeId];
    if (!n) return;

    let newShape = targetShape;
    if (!newShape || typeof newShape !== "string") {
      if (isJumpNode(n)) {
        postStatus(`节点 [${n.id}] 为专用跳转终端节点，双击可修改跳转目标`);
        return;
      }
      // 默认在 矩形 rect [] (并行分支) 与 菱形 rhombus {} (选择分支) 之间切换
      newShape = n.shape === "rect" ? "rhombus" : "rect";
    }

    if (!SHAPE_WRAP[newShape]) {
      newShape = "rect";
    }

    if (n.shape === newShape) {
      postStatus("节点类型未改变");
      return;
    }

    // 如果从 选择分支 (rhombus) 切换到 并行分支 (rect)
    if (n.shape === "rhombus" && newShape === "rect") {
      const checkResult = checkDirectBranchForNode(selectedNodeId);
      if (checkResult.hasDirect) {
        const msg = `无法将节点 [${selectedNodeId}] 切换为并行分支：\n` +
          `分支起点 [${checkResult.splitNode}] 与合流节点 [${checkResult.joinNode}] 之间存在直连连线（中间无节点）。\n` +
          `并行分支的任意支路中间必须包含节点，不能为空！`;
        window.alert(msg);
        postError(`不能切换为并行分支：分支起点 [${checkResult.splitNode}] 与合流节点 [${checkResult.joinNode}] 之间存在直连连线`);
        return;
      }
    }

    pushHistory();
    n.shape = newShape;

    const shapeDescs = {
      rect: "矩形 [并行分支]",
      rhombus: "菱形 {选择分支}",
      round: "圆角矩形 ()",
      stadium: "胶囊形 ([])",
      circle: "圆形 (())",
      subroutine: "子程序 [[]]",
    };

    applyModelChange();
    postStatus(`已将节点 [${n.id}] 的类型切换为：${shapeDescs[newShape] || newShape}`);
  }

  // ---------------- 导出 ----------------

  function exportSvg() {
    const svg = diagramEl.querySelector("svg");
    if (!svg) { postError("当前没有可导出的图形"); return; }
    const clone = svg.cloneNode(true);
    clone.setAttribute("xmlns", "http://www.w3.org/2000/svg");
    const data = new XMLSerializer().serializeToString(clone);
    post("exportResult", { format: "svg", data });
  }

  function exportPng() {
    const svg = diagramEl.querySelector("svg");
    if (!svg) { postError("当前没有可导出的图形"); return; }
    const clone = svg.cloneNode(true);
    clone.setAttribute("xmlns", "http://www.w3.org/2000/svg");
    const svgText = new XMLSerializer().serializeToString(clone);
    const svgBlobUrl = "data:image/svg+xml;charset=utf-8," + encodeURIComponent(svgText);

    const bbox = svg.viewBox && svg.viewBox.baseVal && svg.viewBox.baseVal.width
      ? svg.viewBox.baseVal
      : { width: svg.clientWidth || 800, height: svg.clientHeight || 600 };

    const img = new Image();
    img.onload = () => {
      const scale = 2; // 提升导出清晰度
      const canvas = document.createElement("canvas");
      canvas.width = bbox.width * scale;
      canvas.height = bbox.height * scale;
      const ctx = canvas.getContext("2d");
      ctx.fillStyle = "#ffffff";
      ctx.fillRect(0, 0, canvas.width, canvas.height);
      ctx.scale(scale, scale);
      ctx.drawImage(img, 0, 0, bbox.width, bbox.height);
      const dataUrl = canvas.toDataURL("image/png");
      post("exportResult", { format: "png", data: dataUrl });
    };
    img.onerror = () => postError("PNG 导出失败：SVG 转图片出错");
    img.src = svgBlobUrl;
  }

  // ---------------- 初始化 ----------------

  function init() {
    if (typeof mermaid === "undefined") {
      diagramEl.textContent = "无法加载 Mermaid，请检查本地 js/vendor/mermaid.min.js 是否完整。";
      postError("mermaid.js 未加载");
      return;
    }
    mermaid.initialize({ startOnLoad: false, theme: "default", securityLevel: "loose" });

    const containerEl = document.getElementById("diagram-container");
    if (containerEl) {
      containerEl.addEventListener("wheel", (e) => {
        if (e.ctrlKey) {
          e.preventDefault();
          if (e.deltaY < 0) {
            zoomIn();
          } else {
            zoomOut();
          }
        }
      }, { passive: false });
    }

    postStatus("图形引擎初始化完成");
  }

  init();

  // 暴露少量调试接口
  window.__mermaidEditor = { getModel: () => model, generateMermaid: () => generateMermaid(model, { forRender: false }) };
})();
