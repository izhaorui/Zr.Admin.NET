using ZR.Workflow.Helper;

namespace ZR.Workflow.Model.Topology
{
    /// <summary>
    /// 流程定义静态体检（不连库、不改状态，纯拓扑分析）。
    ///
    /// 目的：在**保存/发布/发起之前**发现"条件分支死路"等配置缺陷，避免流程上线后出现
    /// 「条件全不满足 → 引擎按终点处理、实例被直接置为通过（漏审）」或「条件配置错误 → 审批时抛异常（卡死）」。
    ///
    /// 检查项（与引擎真实流转语义对齐，不确定的只报 warning，不断言）：
    /// - EMPTY_FLOW：无节点；
    /// - BROKEN_LINK：连线起点/终点不在本流程（运行到该分支会断链、落到默认分支或直接结束）；
    /// - CONDITION_ERROR：连线条件 JSON/字段/运算符/值配置错误（运行时抛异常，审批该节点必然失败）；
    /// - NO_OUT_LINK：条件网关/并行分叉网关没有任何可用出边（条件全不满足时会直接结束流程）；
    /// - NO_DEFAULT_BRANCH：条件网关出边全部带条件（无默认分支），存在漏审风险；
    /// - FORK_ALL_CONDITIONAL：并行分叉所有出边均带条件（全部不满足则该分叉无激活分支）；
    /// - UNREACHABLE_NODE：从首节点沿连线不可达（永远不会执行；若该节点汇入并行汇聚会导致汇聚永久等待）；
    /// - CONDITION_FIELD_MISSING：条件引用的字段不在表单配置中（运行时取值失败抛异常）；
    /// - DUPLICATE_CONDITION：同一网关多条出边条件完全相同（后者永远不可能命中）；
    /// - CONTRADICTORY_CONDITION：And 组合条件自相矛盾（该分支永远不可能命中）。
    /// </summary>
    public static class WfFlowGraphChecker
    {
        private const string SeverityError = "error";
        private const string SeverityWarning = "warning";

        /// <summary>
        /// 执行静态体检。
        /// </summary>
        /// <param name="flowId">流程定义 Id（仅回显）</param>
        /// <param name="flowName">流程名称（仅回显）</param>
        /// <param name="nodes">节点集合</param>
        /// <param name="links">连线集合</param>
        /// <param name="formItemsJson">流程定义的表单字段配置 JSON（可为空；非空时校验条件字段是否存在）</param>
        public static WfFlowCheckResultDto Check(long flowId, string flowName,
            IEnumerable<WfFlowNode> nodes, IEnumerable<WfNodeLink> links, string formItemsJson = null)
        {
            var nodeList = nodes?.Where(n => n != null).OrderBy(n => n.NodeOrder).ToList() ?? new List<WfFlowNode>();
            var linkList = links?.Where(l => l != null).ToList() ?? new List<WfNodeLink>();
            var result = new WfFlowCheckResultDto { FlowId = flowId, FlowName = flowName };

            if (nodeList.Count == 0)
            {
                AddError(result, "EMPTY_FLOW", null, null, "流程未配置任何节点，无法发起");
                return result;
            }

            var nameById = new Dictionary<long, string>(nodeList.Count);
            foreach (var n in nodeList) nameById[n.NodeId] = n.NodeName;

            // 1. 连线有效性：过滤掉两端不在本流程的脏连线（保存时已排重，这里防导入/历史数据）
            var validLinks = new List<WfNodeLink>(linkList.Count);
            foreach (var link in linkList)
            {
                if (!nameById.ContainsKey(link.SourceNodeId))
                {
                    AddError(result, "BROKEN_LINK", null, null,
                        $"存在起点不属于本流程的连线（起点 #{link.SourceNodeId} → 终点 #{link.TargetNodeId}），该连线不会生效");
                    continue;
                }
                if (!nameById.ContainsKey(link.TargetNodeId))
                {
                    var sourceName = nameById[link.SourceNodeId];
                    AddError(result, "BROKEN_LINK", link.SourceNodeId, sourceName,
                        $"「{sourceName}」的出边目标 #{link.TargetNodeId} 不在本流程中，走到该分支会断链（引擎将跳过该出边，可能直接结束流程）");
                    continue;
                }
                if (link.SourceNodeId == link.TargetNodeId) continue;
                validLinks.Add(link);
            }

            if (validLinks.Count == 0)
            {
                // 与引擎兜底语义一致：整图无任何连线时按 NodeOrder 顺延流转（存量旧模型），不做分支体检
                AddWarning(result, "NO_LINK_MODEL", null, null,
                    "本流程未配置任何连线，引擎将按节点顺序顺延流转（旧模型）；条件分支/并行分支均不会生效，建议补齐连线");
                result.Pass = result.Errors.Count == 0;
                return result;
            }

            var topo = WfWorkflowTopologyBuilder.BuildTopology(nodeList, validLinks);
            var formFields = TryParseFormFields(formItemsJson);

            // 2. 逐节点检查（条件配置、网关出口、条件重复/矛盾、条件字段）
            foreach (var node in nodeList)
            {
                var kind = (WfNodeType)node.NodeType;
                var outLinks = topo.GetOutLinks(node.NodeId);

                foreach (var link in outLinks.Where(l => l.ConditionError != null))
                {
                    AddError(result, "CONDITION_ERROR", node.NodeId, node.NodeName,
                        $"「{node.NodeName}」→「{TargetName(nameById, link.TargetNodeId)}」：{link.ConditionError}");
                }

                if (kind == WfNodeType.Condition)
                {
                    CheckExclusiveGateway(result, node, topo, nameById);
                }
                else if (kind == WfNodeType.ParallelFork)
                {
                    if (outLinks.Count == 0)
                    {
                        AddError(result, "NO_OUT_LINK", node.NodeId, node.NodeName,
                            $"并行分叉网关「{node.NodeName}」没有任何出边，到达后无分支可激活，实例会被直接置为通过（漏审）");
                    }
                    else if (outLinks.All(l => l.HasCondition))
                    {
                        AddWarning(result, "FORK_ALL_CONDITIONAL", node.NodeId, node.NodeName,
                            $"并行分叉网关「{node.NodeName}」的所有出边均带条件且无默认分支，若条件全部不满足则该分叉无任何激活分支，实例会被直接置为通过（漏审）");
                    }
                }

                // 条件字段是否都在表单配置中（运行时字段取不到会抛"条件配置错误"，审批该节点必然失败）
                if (formFields != null && formFields.Count > 0)
                {
                    foreach (var link in outLinks.Where(l => l.Condition != null))
                    {
                        foreach (var field in CollectFields(link.Condition).Distinct(StringComparer.OrdinalIgnoreCase))
                        {
                            if (formFields.Contains(field)) continue;
                            AddWarning(result, "CONDITION_FIELD_MISSING", node.NodeId, node.NodeName,
                                $"「{node.NodeName}」→「{TargetName(nameById, link.TargetNodeId)}」的条件引用了表单中不存在的字段「{field}」，运行时取不到值将抛条件配置错误，流程无法继续");
                        }
                    }
                }

                // And 组合条件自相矛盾 → 该分支永远不可能命中
                foreach (var link in outLinks.Where(l => l.Condition != null))
                {
                    var reason = FindContradiction(link.Condition);
                    if (reason == null) continue;
                    AddWarning(result, "CONTRADICTORY_CONDITION", node.NodeId, node.NodeName,
                        $"「{node.NodeName}」→「{TargetName(nameById, link.TargetNodeId)}」的条件自相矛盾（{reason}），该分支永远无法命中");
                }
            }

            // 3. 不可达节点（从首节点沿连线 BFS；并行分组内成员视为同一激活单元）
            CheckUnreachable(result, nodeList, topo, nameById);

            result.Pass = result.Errors.Count == 0;
            return result;
        }

        /// <summary>
        /// 排他条件网关：出口齐全性与默认分支。
        /// 引擎语义：所有条件都不满足且无默认分支时，会把实例直接置为通过（跳过后续审批），
        /// 因此「无默认分支」属漏审风险（warning），「无任何出边」属明确配置缺陷（error）。
        /// </summary>
        private static void CheckExclusiveGateway(WfFlowCheckResultDto result, WfFlowNode node,
            WorkflowTopology topo, Dictionary<long, string> nameById)
        {
            var outLinks = topo.GetOutLinks(node.NodeId);
            if (outLinks.Count == 0)
            {
                AddError(result, "NO_OUT_LINK", node.NodeId, node.NodeName,
                    $"条件网关「{node.NodeName}」没有任何出边，条件无处可走，实例会被直接置为通过（漏审）");
                return;
            }

            if (outLinks.All(l => l.HasCondition))
            {
                AddWarning(result, "NO_DEFAULT_BRANCH", node.NodeId, node.NodeName,
                    $"条件网关「{node.NodeName}」的出边全部带条件且未配置默认分支（无条件出边），当表单值不满足任一条件时不会走任何审批，实例会被直接置为通过（漏审）");
            }

            // 同一网关多条出边条件完全相同：引擎按 Sort 顺序取第一条命中，后者永远不可能命中
            var seen = new Dictionary<string, ResolvedOutLink>(StringComparer.Ordinal);
            foreach (var link in outLinks.Where(l => l.Condition != null))
            {
                var key = JsonConvert.SerializeObject(link.Condition);
                if (seen.TryGetValue(key, out var first))
                {
                    AddWarning(result, "DUPLICATE_CONDITION", node.NodeId, node.NodeName,
                        $"条件网关「{node.NodeName}」的两条出边条件完全相同（→「{TargetName(nameById, first.TargetNodeId)}」与「{TargetName(nameById, link.TargetNodeId)}」），后者永远无法命中");
                }
                else
                {
                    seen[key] = link;
                }
            }
        }

        /// <summary>
        /// 从首节点出发做可达性分析。首节点口径与引擎 PrepareStartFlow 一致：
        /// 首个审批/抄送节点，没有则取首个条件网关/并行分叉网关。
        /// </summary>
        private static void CheckUnreachable(WfFlowCheckResultDto result, List<WfFlowNode> nodeList,
            WorkflowTopology topo, Dictionary<long, string> nameById)
        {
            var start = nodeList.FirstOrDefault(n => n.NodeType == (int)WfNodeType.Audit || n.NodeType == (int)WfNodeType.Cc)
                        ?? nodeList.FirstOrDefault(n => n.NodeType == (int)WfNodeType.Condition
                                                        || n.NodeType == (int)WfNodeType.ParallelFork
                                                        || n.NodeType == (int)WfNodeType.ParallelJoin);
            if (start == null) return;

            var reachable = new HashSet<long> { start.NodeId };
            var queue = new Queue<long>();
            queue.Enqueue(start.NodeId);
            while (queue.Count > 0)
            {
                var id = queue.Dequeue();
                foreach (var link in topo.GetOutLinks(id))
                {
                    if (reachable.Add(link.TargetNodeId)) queue.Enqueue(link.TargetNodeId);
                }

                // 并行分组为同一激活单元：任一成员被激活时整组同时 fork，组内成员即便无入边也应视为可达
                var node = topo.GetNode(id);
                if (node == null || node.ParallelGroup <= 0) continue;
                foreach (var member in topo.GetGroupNodes(node.ParallelGroup))
                {
                    if (reachable.Add(member.NodeId)) queue.Enqueue(member.NodeId);
                }
            }

            foreach (var node in nodeList)
            {
                // 开始/结束节点由引擎隐式处理，不参与可达性告警
                if (node.NodeType == (int)WfNodeType.Start || node.NodeType == (int)WfNodeType.End) continue;
                if (reachable.Contains(node.NodeId)) continue;

                // 不可达且汇入并行汇聚：汇聚会永久等待该分支 → 真正的卡死
                var hitJoin = topo.GetOutLinks(node.NodeId)
                    .Any(l => topo.NodeKind.TryGetValue(l.TargetNodeId, out var k) && k == WfNodeType.ParallelJoin);
                AddWarning(result, "UNREACHABLE_NODE", node.NodeId, node.NodeName, hitJoin
                    ? $"「{nameById[node.NodeId]}」从首节点沿连线不可达，但它参与并行汇聚，流程会永久卡在汇聚网关等待该分支"
                    : $"「{nameById[node.NodeId]}」从首节点沿连线不可达（未连线或连线方向异常），流程永远不会执行到该节点");
            }
        }

        private static string TargetName(Dictionary<long, string> nameById, long targetId)
            => nameById.TryGetValue(targetId, out var name) ? name : $"#{targetId}";

        /// <summary>解析表单字段配置（field 集合）；无配置或解析失败返回 null（跳过字段校验，避免误报）。</summary>
        private static HashSet<string> TryParseFormFields(string formItemsJson)
        {
            if (string.IsNullOrWhiteSpace(formItemsJson)) return null;
            try
            {
                var labels = WfFormTextHelper.ParseFieldLabels(formItemsJson);
                if (labels == null || labels.Count == 0) return null;
                return new HashSet<string>(labels.Keys, StringComparer.OrdinalIgnoreCase);
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>递归收集条件中引用的字段（跳过组合条件节点自身）。</summary>
        private static IEnumerable<string> CollectFields(WfLinkCondition cond)
        {
            if (cond == null) yield break;
            if (cond.IsComposite)
            {
                foreach (var sub in cond.Conditions)
                {
                    foreach (var f in CollectFields(sub)) yield return f;
                }
                yield break;
            }
            if (!string.IsNullOrWhiteSpace(cond.Field)) yield return cond.Field.Trim();
        }

        /// <summary>
        /// 查找 And 组合条件中的自相矛盾（只看可判定为"必然不成立"的同字段约束）。
        /// Or 组合无法用区间简单判定，直接跳过；无法解析为数值的按字符串处理，不做数值判定。
        /// </summary>
        private static string FindContradiction(WfLinkCondition cond)
        {
            if (cond == null || !cond.IsComposite) return null;
            if (IsOr(cond)) return null;

            var leaves = new List<WfLinkCondition>();
            CollectAndLeaves(cond, leaves);

            foreach (var g in leaves.Where(l => !string.IsNullOrWhiteSpace(l.Field) && l.Op.HasValue)
                                    .GroupBy(l => l.Field.Trim(), StringComparer.OrdinalIgnoreCase))
            {
                var field = g.Key;
                // 等值冲突：同一字段同时等于两个不同值
                var eqs = g.Where(l => (WfConditionOp)l.Op.Value == WfConditionOp.Eq)
                           .Select(l => (l.Value ?? string.Empty).Trim())
                           .Distinct(StringComparer.OrdinalIgnoreCase)
                           .ToList();
                if (eqs.Count > 1)
                    return $"字段「{field}」同时要求等于「{eqs[0]}」和「{eqs[1]}」";

                NumBound lower = null, upper = null;
                foreach (var leaf in g)
                {
                    if (!TryNum(leaf.Value, out var v)) continue;
                    switch ((WfConditionOp)leaf.Op.Value)
                    {
                        case WfConditionOp.Gt: lower = MergeLower(lower, v, false); break;
                        case WfConditionOp.Ge: lower = MergeLower(lower, v, true); break;
                        case WfConditionOp.Lt: upper = MergeUpper(upper, v, false); break;
                        case WfConditionOp.Le: upper = MergeUpper(upper, v, true); break;
                        case WfConditionOp.Eq:
                            lower = MergeLower(lower, v, true);
                            upper = MergeUpper(upper, v, true);
                            break;
                    }
                }
                if (lower == null || upper == null) continue;
                if (lower.Value > upper.Value)
                    return $"字段「{field}」被同时要求大于等于 {lower.Value} 且小于等于 {upper.Value}";
                if (lower.Value == upper.Value && !(lower.Inclusive && upper.Inclusive))
                    return $"字段「{field}」被同时要求大于和小于 {lower.Value}";
            }
            return null;
        }

        /// <summary>收集 And 语义下必然同时成立的叶子条件；遇到 Or 子句整块跳过（其子条件不必然成立）。</summary>
        private static void CollectAndLeaves(WfLinkCondition cond, List<WfLinkCondition> leaves)
        {
            if (cond == null) return;
            if (!cond.IsComposite)
            {
                leaves.Add(cond);
                return;
            }
            if (IsOr(cond)) return;
            foreach (var sub in cond.Conditions) CollectAndLeaves(sub, leaves);
        }

        private static bool IsOr(WfLinkCondition cond)
            => string.Equals((cond.Logic ?? string.Empty).Trim(), "or", StringComparison.OrdinalIgnoreCase);

        private static bool TryNum(string value, out decimal number)
            => decimal.TryParse((value ?? string.Empty).Trim(), System.Globalization.NumberStyles.Any,
                System.Globalization.CultureInfo.InvariantCulture, out number);

        private static NumBound MergeLower(NumBound cur, decimal value, bool inclusive)
        {
            if (cur == null) return new NumBound { Value = value, Inclusive = inclusive };
            if (value > cur.Value) return new NumBound { Value = value, Inclusive = inclusive };
            if (value == cur.Value && !inclusive) cur.Inclusive = false;
            return cur;
        }

        private static NumBound MergeUpper(NumBound cur, decimal value, bool inclusive)
        {
            if (cur == null) return new NumBound { Value = value, Inclusive = inclusive };
            if (value < cur.Value) return new NumBound { Value = value, Inclusive = inclusive };
            if (value == cur.Value && !inclusive) cur.Inclusive = false;
            return cur;
        }

        private sealed class NumBound
        {
            public decimal Value { get; set; }
            public bool Inclusive { get; set; }
        }

        private static void AddError(WfFlowCheckResultDto result, string code, long? nodeId, string nodeName, string message)
            => result.Errors.Add(new WfFlowCheckIssueDto
            {
                Severity = SeverityError,
                Code = code,
                NodeId = nodeId,
                NodeName = nodeName,
                Message = message
            });

        private static void AddWarning(WfFlowCheckResultDto result, string code, long? nodeId, string nodeName, string message)
            => result.Warnings.Add(new WfFlowCheckIssueDto
            {
                Severity = SeverityWarning,
                Code = code,
                NodeId = nodeId,
                NodeName = nodeName,
                Message = message
            });
    }
}