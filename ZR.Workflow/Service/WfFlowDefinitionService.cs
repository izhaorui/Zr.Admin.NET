namespace ZR.Workflow.Service
{
    /// <summary>
    /// 流程定义与节点配置服务。
    ///
    /// 职责分层：
    /// - 公共入口：列表/详情/增删改查
    /// - 版本与副本管理：复制(Copy)、版本历史(GetVersions)、现行切换(SetCurrentVersion)、发布(Publish)、另存新版本(SaveAsNewVersion)、回滚(Rollback)
    /// - 私有辅助：节点复制与软删除查询
    ///
    /// 关键约束：
    /// - 软删除统一经由 GetActiveDef(GetVersions/GetActiveDefByCode 由列表路径承担)，列表查询经由 QueryExp，避免散落过滤条件
    /// - 节点新增字段时只需改 CloneNodeForCopy 与 InsertNodes 各一处
    /// - 版本管理不删除历史定义，实例绑定各自 FlowId，旧版可继续承载在途实例
    /// </summary>
    [AppService(ServiceType = typeof(IWfFlowDefinitionService))]
    public class WfFlowDefinitionService : BaseService<WfFlowDefinition>, IWfFlowDefinitionService
    {
        #region 公共入口

        public PagedInfo<WfFlowDefinitionDto> GetList(WfFlowDefinitionQueryDto parm)
        {
            var predicate = QueryExp(parm);
            return Queryable()
                .Where(predicate.ToExpression())
                .OrderByDescending(f => f.FlowId)
                .ToPage<WfFlowDefinition, WfFlowDefinitionDto>(parm);
        }

        public WfFlowDefinitionDto GetInfo(long flowId)
        {
            var def = GetActiveDef(flowId);
            if (def == null) return null;
            var dto = def.Adapt<WfFlowDefinitionDto>();
            dto.Nodes = GetOrderedNodes(flowId).Adapt<List<WfFlowNodeDto>>();
            dto.NodeLinks = GetNodeLinks(flowId).Adapt<List<WfNodeLinkDto>>();
            return dto;
        }

        public List<WfFlowNodeDto> GetNodes(long flowId)
        {
            return GetOrderedNodes(flowId).Adapt<List<WfFlowNodeDto>>();
        }

        /// <summary>
        /// 流程静态体检（不落库、不改状态）：条件分支死路（网关无默认分支/无出口）、不可达节点、
        /// 条件配置错误/重复/自相矛盾、条件字段不在表单等。
        /// 支持两种用法：传 FlowId 体检已保存定义；传 Nodes/NodeLinks 体检设计器中尚未保存的草稿。
        /// <see cref="Publish"/> 发布前会自动执行一次并阻断 error。
        /// </summary>
        public WfFlowCheckResultDto Check(WfFlowCheckInputDto parm)
        {
            if (parm == null) throw new CustomException(ResultCode.CUSTOM_ERROR, "参数错误", null);

            // 草稿体检：直接分析传入结构，避免"必须先保存才能校验"
            if (parm.Nodes != null && parm.Nodes.Count > 0)
            {
                var draftNodes = parm.Nodes.Adapt<List<WfFlowNode>>();
                var draftLinks = (parm.NodeLinks ?? new List<WfNodeLinkDto>()).Adapt<List<WfNodeLink>>();
                return WfFlowGraphChecker.Check(parm.FlowId, null, draftNodes, draftLinks);
            }

            if (parm.FlowId <= 0) throw new CustomException(ResultCode.CUSTOM_ERROR, "请选择要体检的流程", null);
            var def = GetActiveDef(parm.FlowId)
                ?? throw new CustomException(ResultCode.CUSTOM_ERROR, "流程定义不存在", null);
            return WfFlowGraphChecker.Check(def.FlowId, def.FlowName,
                GetOrderedNodes(def.FlowId), GetNodeLinks(def.FlowId), def.FormItems);
        }

        public WfFlowDefinition Add(WfFlowDefinitionDto dto)
        {
            var userName = App.HttpContext?.GetName();
            // 流程编码严格唯一：同一 FlowCode 视为同一流程的不同版本，新增独立流程必须走新编码；
            // 想加版本应走"另存为新版本"，而非重复 Add 同一 FlowCode。
            if (Queryable().Any(f => f.IsDelete == 0 && f.FlowCode == dto.FlowCode))
                throw new CustomException(ResultCode.CUSTOM_ERROR, $"流程编码「{dto.FlowCode}」已存在，请换一个或改用版本管理", null);
            ValidateLinks(dto.Nodes, dto.NodeLinks); // link 为唯一串联事实：非结束节点必须有出边
            ValidateRejectTargets(dto.Nodes);
            var def = dto.Adapt<WfFlowDefinition>().ToCreate(App.HttpContext);
            var result = UseTran(() =>
            {
                def = InsertReturnEntity(def) ?? throw new CustomException("添加流程定义失败");
                var nodeMap = InsertNodes(def.FlowId, dto.Nodes, userName);
                InsertLinks(def.FlowId, dto.NodeLinks, userName, nodeMap);
            });
            if (!result.IsSuccess)
                throw new CustomException(ResultCode.CUSTOM_ERROR, "添加失败", result.ErrorMessage);
            return def;
        }

        public int Update(WfFlowDefinitionDto dto)
        {
            var userName = App.HttpContext?.GetName();
            // 保留数据库中的 FlowCode / Version / IsDraft，避免编辑时版本号或草稿态被客户端覆盖
            var existing = GetActiveDef(dto.FlowId)
                ?? throw new CustomException(ResultCode.CUSTOM_ERROR, "流程定义不存在", null);
            // 就地编辑保护：本方法按 FlowId 整体替换节点（硬删重建、NodeId 全换新），只要已产生实例即会破坏数据——
            // 在途实例（审批中/挂起）的任务与活动集仍指向旧 NodeId，审批/超时流转会异常；历史实例的审批记录仅存 NodeId
            // （WfFlowRecord 无节点名快照，展示靠 LeftJoin 节点表），旧节点删除后记录节点名全部丢失。
            // 故与版本管理设计一致：编辑须走「另存为新版本」，旧版冻结承载既有实例。
            var instanceCount = Context.Queryable<WfFlowInstance>()
                .Where(i => i.FlowId == dto.FlowId)
                .Count();
            if (instanceCount > 0)
            {
                throw new CustomException(ResultCode.CUSTOM_ERROR,
                    "该流程已产生审批实例，就地编辑会重建节点并破坏在途流程与历史记录，请使用「另存为新版本」", null);
            }
            var def = dto.Adapt<WfFlowDefinition>().ToUpdate(App.HttpContext);
            def.FlowCode = existing.FlowCode;
            def.Version = existing.Version;
            def.IsDraft = existing.IsDraft; // 编辑不清除草稿态，仅发布可改变
            ValidateLinks(dto.Nodes, dto.NodeLinks); // link 为唯一串联事实：非结束节点必须有出边
            ValidateRejectTargets(dto.Nodes);
            var result = UseTran(() =>
            {
                Update(def, true, "修改流程定义");
                // 节点整体替换：先删旧连线再删旧节点（连线依赖节点），随后重建
                Context.Deleteable<WfNodeLink>().Where(l => l.FlowId == dto.FlowId).ExecuteCommand();
                Context.Deleteable<WfFlowNode>().Where(n => n.FlowId == dto.FlowId).ExecuteCommand();
                var nodeMap = InsertNodes(dto.FlowId, dto.Nodes, userName);
                InsertLinks(dto.FlowId, dto.NodeLinks, userName, nodeMap);
            });
            if (!result.IsSuccess)
                throw new CustomException(ResultCode.CUSTOM_ERROR, "修改失败", result.ErrorMessage);
            return 1;
        }

        public int Delete(long[] ids)
        {
            // 删除前置校验：若仍存在未结束（审批中=0 / 撤回=3）的实例，禁止删除。
            // 避免活跃流程被隐藏后管理混乱（待办列表仍存活、但定义已在前台不可见）。
            var runningCount = Context.Queryable<WfFlowInstance>()
                .Where(i => ids.Contains(i.FlowId) && (i.Status == 0 || i.Status == 3))
                .Count();
            if (runningCount > 0)
            {
                throw new CustomException(ResultCode.CUSTOM_ERROR, "该流程仍存在进行中或已撤回的实例，无法删除", null);
            }

            // 软删除：仅标记 IsDelete=1，保留节点/实例/任务/记录等历史数据。
            // 引擎（WfEngineService）按 FlowId 取定义/节点时不过滤 IsDelete，
            // 因此已发起的在途实例仍可继续流转直至结束，不会因定义"删除"而中断或报错。
            var rows = Context.Updateable<WfFlowDefinition>()
                .Where(f => ids.Contains(f.FlowId))
                .SetColumns(it => new WfFlowDefinition { IsDelete = 1 })
                .ExecuteCommand();
            return rows;
        }

        #endregion

        #region 版本与副本管理

        /// <summary>
        /// 复制流程定义及其节点配置：生成一份停用状态的副本。
        /// 副本编码为「原编码_copy／_copy2…」（自动避让已存在的编码），
        /// 副本名称加「_副本」后缀，避免与源定义冲突；节点配置一并复制。
        /// </summary>
        public long Copy(long flowId, string userName)
        {
            return CloneDefAndNodes(
                flowId,
                defFactory: src => new WfFlowDefinition
                {
                    FlowCode = GenCopyCode(src.FlowCode),
                    FlowName = src.FlowName + "_副本",
                    FormType = src.FormType,
                    DesignType = src.DesignType,
                    Status = 0, // 副本默认停用，确认后再启用，避免误发起
                    FormItems = src.FormItems,
                    DesignJson = src.DesignJson,
                    Remark = src.Remark,
                    Create_by = userName,
                    Create_time = DateTime.Now,
                    Update_by = userName,
                    Update_time = DateTime.Now
                },
                errorLabel: "复制流程定义失败",
                userName: userName);
        }

        /// <summary>
        /// 查询某流程编码下的全部版本（含已冻结的历史版本），按 Version 升序，并标记现行版本
        /// </summary>
        public List<WfFlowDefinitionDto> GetVersions(string flowCode)
        {
            if (string.IsNullOrEmpty(flowCode))
                return new List<WfFlowDefinitionDto>();
            var list = Queryable()
                .Where(f => f.IsDelete == 0 && f.FlowCode == flowCode)
                .OrderBy(f => f.Version)
                .ToList()
                .Adapt<List<WfFlowDefinitionDto>>();
            // 现行版本 = 同 FlowCode 下 Status=1 且 IsDraft=0 的唯一版本
            var current = list.FirstOrDefault(x => x.Status == 1 && x.IsDraft == 0);
            if (current != null) current.IsCurrent = true;
            return list;
        }

        /// <summary>
        /// 设为现行版本：启用目标版本(Status=1,IsDraft=0)，并停用同 FlowCode 下其他所有版本，
        /// 保证同一流程编码下现行版本唯一。目标版本若为草稿则会一并发布。
        /// </summary>
        public int SetCurrentVersion(long flowId, string userName)
        {
            var target = GetActiveDef(flowId)
                ?? throw new CustomException(ResultCode.CUSTOM_ERROR, "流程定义不存在", null);

            var result = UseTran(() =>
            {
                // 同 FlowCode 其他版本全部停用（保留历史，仅取消现行资格）
                Context.Updateable<WfFlowDefinition>()
                    .Where(f => f.IsDelete == 0 && f.FlowCode == target.FlowCode && f.FlowId != flowId)
                    .SetColumns(it => new WfFlowDefinition { Status = 0 })
                    .ExecuteCommand();
                // 目标版本：启用 + 发布（非草稿）
                Context.Updateable<WfFlowDefinition>()
                    .Where(f => f.FlowId == flowId)
                    .SetColumns(it => new WfFlowDefinition { Status = 1, IsDraft = 0, Update_by = userName, Update_time = DateTime.Now })
                    .ExecuteCommand();
            });
            if (!result.IsSuccess)
                throw new CustomException(ResultCode.CUSTOM_ERROR, "设为现行版本失败", result.ErrorMessage);
            return 1;
        }

        /// <summary>
        /// 发布草稿版本：将 IsDraft=1 的草稿转为正式(IsDraft=0)。
        /// 不会自动停用其他版本；如需切换现行请调用 SetCurrentVersion。
        /// </summary>
        public int Publish(long flowId, string userName)
        {
            var target = GetActiveDef(flowId)
                ?? throw new CustomException(ResultCode.CUSTOM_ERROR, "流程定义不存在", null);
            if (target.IsDraft == 0)
                throw new CustomException(ResultCode.CUSTOM_ERROR, "该版本已是正式版，无需发布", null);

            // 发布前静态体检：阻断断链/条件配置错误/网关无出口等必然导致漏审或卡死的配置。
            // 死路风险（无默认分支、不可达节点等）只返回 warning，不阻断发布，由设计器提示。
            var check = Check(new WfFlowCheckInputDto { FlowId = flowId });
            if (!check.Pass)
                throw new CustomException(ResultCode.CUSTOM_ERROR,
                    $"流程体检未通过，无法发布：{check.Errors[0].Message}", null);

            var rows = Context.Updateable<WfFlowDefinition>()
                .Where(f => f.FlowId == flowId)
                .SetColumns(it => new WfFlowDefinition { IsDraft = 0, Update_by = userName, Update_time = DateTime.Now })
                .ExecuteCommand();
            return rows;
        }

        /// <summary>
        /// 另存为新版本：复制当前定义（FlowCode 不变）与节点到新的 FlowId，
        /// Version = 该 FlowCode 当前最大版本 + 1；旧版本冻结保留，不影响在途实例。
        /// 生成草稿态（IsDraft=1），需手动发布/设为现行后才可发起。
        /// </summary>
        public long SaveAsNewVersion(long flowId, string userName)
        {
            return SaveAsNewVersionInternal(flowId, userName, "另存新版本");
        }

        /// <summary>
        /// 版本回滚：将指定历史版本复制为一份新的最高版本（草稿态），保留完整版本链路。
        /// 例如当前 v3 回滚到 v1 → 生成 v4（节点/表单内容与 v1 相同），旧版不受影响。
        /// </summary>
        public long Rollback(long flowId, string userName)
        {
            return SaveAsNewVersionInternal(flowId, userName, "回滚");
        }

        /// <summary>
        /// 导入流程定义：以导出 JSON 数据新建流程。
        /// 重置 FlowId/状态/版本/草稿态（导出数据不携带运行态语义），随后走 Add 保存链路——
        /// FlowCode 唯一校验、连线校验（ValidateLinks）、节点/连线写入与重映射全部复用 Add，无第二套导入逻辑。
        /// </summary>
        public WfFlowDefinition Import(WfFlowDefinitionDto dto)
        {
            if (dto == null) throw new CustomException(ResultCode.CUSTOM_ERROR, "导入数据为空", null);
            if (string.IsNullOrWhiteSpace(dto.FlowCode) || string.IsNullOrWhiteSpace(dto.FlowName))
                throw new CustomException(ResultCode.CUSTOM_ERROR, "导入数据缺少流程编码或名称", null);
            if (dto.Nodes == null || dto.Nodes.Count == 0)
                throw new CustomException(ResultCode.CUSTOM_ERROR, "导入数据不含任何节点，请确认导入的是流程定义导出文件", null);

            dto.FlowId = 0;
            dto.Status = 0;   // 导入后默认停用，确认配置无误后再启用
            dto.Version = 1;
            dto.IsDraft = 0;
            dto.IsCurrent = false;
            return Add(dto);
        }

        /// <summary>
        /// 内部：复制某版本定义与节点到新 FlowId，Version=该 FlowCode 当前最大+1，默认草稿态。
        /// 供 SaveAsNewVersion(手动另存) 与 Rollback(回滚) 共用。
        /// </summary>
        private long SaveAsNewVersionInternal(long flowId, string userName, string reason)
        {
            return CloneDefAndNodes(
                flowId,
                defFactory: src => new WfFlowDefinition
                {
                    FlowCode = src.FlowCode,
                    FlowName = src.FlowName,
                    FormType = src.FormType,
                    DesignType = src.DesignType,
                    Status = 0, // 回滚/另存均为草稿停用态，需手动发布/设现行
                    FormItems = src.FormItems,
                    DesignJson = src.DesignJson,
                    Version = GetNextVersion(src.FlowCode),
                    IsDraft = 1,
                    Remark = src.Remark,
                    Create_by = userName,
                    Create_time = DateTime.Now,
                    Update_by = userName,
                    Update_time = DateTime.Now
                },
                errorLabel: $"{reason}失败",
                userName: userName);
        }

        #endregion

        #region 私有辅助 —— 节点复制

        /// <summary>
        /// 新增/复制节点时构造实体的唯一入口。新增 WfFlowNode 字段时只需改本方法一处，
        /// InsertNodes / CloneDefAndNodes 自动覆盖。
        /// </summary>
        private static WfFlowNode CloneNodeForCopy(WfFlowNode src, long newFlowId, string userName)
        {
            return new WfFlowNode
            {
                FlowId = newFlowId,
                NodeName = src.NodeName,
                NodeType = src.NodeType,
                ApproverType = src.ApproverType,
                ApproverId = src.ApproverId,
                ApproverNames = src.ApproverNames,
                NodeOrder = src.NodeOrder,
                SignType = src.SignType,
                PassRatio = src.PassRatio,
                VetoMode = src.VetoMode,
                OpinionRequired = src.OpinionRequired,
                ConditionField = src.ConditionField,
                ConditionOp = src.ConditionOp,
                ConditionValue = src.ConditionValue,
                ParallelGroup = src.ParallelGroup,
                EnterWebhookId = src.EnterWebhookId,
                LeaveWebhookId = src.LeaveWebhookId,
                RejectStrategy = src.RejectStrategy,
                RejectTargetNodeId = src.RejectTargetNodeId,
                EmptyApproverStrategy = src.EmptyApproverStrategy,
                DefaultApproverId = src.DefaultApproverId,
                DefaultApproverName = src.DefaultApproverName,
                TimeoutHours = src.TimeoutHours,
                TimeoutAction = src.TimeoutAction,
                TimeoutTransferUserId = src.TimeoutTransferUserId,
                SkipDuplicateMode = src.SkipDuplicateMode,
                FieldPermission = src.FieldPermission,
                Create_by = userName,
                Create_time = DateTime.Now
            };
        }

        /// <summary>
        /// 写入节点并返回「客户端节点Id(clientId) → 新生成 NodeId」映射。
        /// clientId 即前端传入的 <see cref="WfFlowNodeDto.NodeId"/>：编辑时为旧 NodeId、新增时为前端自管的临时 Id（如负数/0）。
        /// 返回的映射供调用方把连线(link)的 SourceNodeId/TargetNodeId 重映射为新 NodeId，
        /// 同时也用于把本批节点的 RejectTargetNodeId（驳回到指定节点）按同一映射重映射为新主键，
        /// 避免前端传负数临时 id 时落库指向不存在的节点。
        /// 节点为空返回空字典。
        /// </summary>
        private Dictionary<long, long> InsertNodes(long flowId, List<WfFlowNodeDto> nodes, string userName)
        {
            var map = new Dictionary<long, long>();
            if (nodes == null || nodes.Count == 0) return map;
            // Dto → 实体 走 Adapt 后再走 CloneNodeForCopy，保证后续字段扩展只改一处。
            // 注意：RejectTargetNodeId 暂置 0（引用尚未生成的新节点），待本批全部写入、map 就绪后再回填重映射值。
            var entities = nodes.Select(n =>
            {
                var e = CloneNodeForCopy(n.Adapt<WfFlowNode>(), flowId, userName);
                e.RejectTargetNodeId = 0;
                return e;
            }).ToList();
            // 逐个插入以拿到新 NodeId（InsertReturnEntity 返回带 Id 的实体），建立 clientId→newId 映射
            for (var i = 0; i < nodes.Count; i++)
            {
                var saved = Context.Insertable(entities[i]).ExecuteReturnEntity() ?? throw new CustomException("写入流程节点失败");
                map[nodes[i].NodeId] = saved.NodeId;
            }
            // 驳回目标节点重映射：前端传来的是目标节点的 clientId（编辑为旧主键、新增为负数临时 id），
            // 必须按本批 map 翻译成新主键；未命中（如指向别的流程节点）保持原值，由引擎运行时校验。
            var needUpdate = false;
            for (var i = 0; i < nodes.Count; i++)
            {
                var raw = nodes[i].RejectTargetNodeId;
                if (raw == 0 || !raw.HasValue) continue;
                if (map.TryGetValue(raw.Value, out var newId))
                {
                    entities[i].RejectTargetNodeId = newId;
                    needUpdate = true;
                }
            }
            if (needUpdate)
            {
                Context.Updateable(entities.Where(e => e.RejectTargetNodeId > 0).ToList())
                    .UpdateColumns(e => new { e.RejectTargetNodeId })
                    .ExecuteCommand();
            }
            return map;
        }

        /// <summary>
        /// 复制源定义的节点到新 FlowId。无源节点则跳过。
        /// 返回「源 NodeId → 新 NodeId」映射，供复制连线时重映射。
        /// </summary>
        private Dictionary<long, long> CloneNodesToNewFlow(long srcFlowId, long newFlowId, string userName)
        {
            var map = new Dictionary<long, long>();
            var srcNodes = GetOrderedNodes(srcFlowId);
            if (srcNodes.Count == 0) return map;
            var copies = new List<WfFlowNode>(srcNodes.Count);
            var rawTargets = new List<long?>(srcNodes.Count);
            foreach (var n in srcNodes)
            {
                var copy = CloneNodeForCopy(n, newFlowId, userName);
                rawTargets.Add(copy.RejectTargetNodeId);
                copy.RejectTargetNodeId = 0;
                copy = Context.Insertable(copy).ExecuteReturnEntity() ?? throw new CustomException("复制流程节点失败");
                map[n.NodeId] = copy.NodeId;
                copies.Add(copy);
            }
            var needUpdate = new List<WfFlowNode>();
            for (var i = 0; i < copies.Count; i++)
            {
                var raw = rawTargets[i];
                if (raw == null || raw.Value == 0) continue;
                if (!map.TryGetValue(raw.Value, out var newTarget)) continue;
                copies[i].RejectTargetNodeId = newTarget;
                needUpdate.Add(copies[i]);
            }
            if (needUpdate.Count > 0)
            {
                Context.Updateable(needUpdate).UpdateColumns(e => new { e.RejectTargetNodeId }).ExecuteCommand();
            }
            return map;
        }

        #endregion

        #region 私有辅助 —— 软删除查询 / 排序节点

        /// <summary>
        /// 取未删除的定义；不存在返回 null（不抛，由调用方决定文案）。
        /// </summary>
        private WfFlowDefinition GetActiveDef(long flowId)
        {
            return Queryable().Where(f => f.IsDelete == 0 && f.FlowId == flowId).First();
        }

        /// <summary>
        /// 取某 FlowCode 当前最大版本号（已软删除的不算），无则视为 0。
        /// </summary>
        private int GetNextVersion(string flowCode)
        {
            return Queryable()
                .Where(f => f.IsDelete == 0 && f.FlowCode == flowCode)
                .Select(f => f.Version)
                .ToList()
                .DefaultIfEmpty(0)
                .Max() + 1;
        }

        /// <summary>
        /// 按 NodeOrder 升序取某 FlowId 的全部节点（含已软删除定义的节点，仅本服务内部使用，
        /// 不依赖 IsDelete 过滤——节点行没有 IsDelete 字段）。
        /// </summary>
        private List<WfFlowNode> GetOrderedNodes(long flowId)
        {
            return Context.Queryable<WfFlowNode>()
                .Where(n => n.FlowId == flowId)
                .OrderBy(n => n.NodeOrder)
                .ToList();
        }

        /// <summary>
        /// 取某 FlowId 的全部节点连线（按 Sort 升序），供详情返回与复制读取。
        /// </summary>
        private List<WfNodeLink> GetNodeLinks(long flowId)
        {
            return Context.Queryable<WfNodeLink>()
                .Where(l => l.FlowId == flowId)
                .OrderBy(l => l.Sort)
                .ToList();
        }

        /// <summary>
        /// 策略 2（驳回到指定节点）保存校验：必须选中本流程中、位于当前节点之前的审批节点。
        /// 策略 3（审批人自选）不要求设计期目标，目标由审批人驳回时提交。
        /// 前端 clientId（含负数临时 id）按 NodeId 对齐；运行态引擎对存量脏数据另有退化逻辑。
        /// </summary>
        private void ValidateRejectTargets(List<WfFlowNodeDto> nodes)
        {
            if (nodes == null || nodes.Count == 0) return;
            var byId = new Dictionary<long, WfFlowNodeDto>();
            foreach (var n in nodes)
            {
                if (n == null) continue;
                byId[n.NodeId] = n;
            }
            foreach (var node in nodes)
            {
                if (node == null || node.NodeType != (int)WfNodeType.Audit) continue;
                if (node.RejectStrategy != (int)WfRejectStrategy.ToSpecifiedNode) continue;
                if (!node.RejectTargetNodeId.HasValue || node.RejectTargetNodeId.Value == 0)
                    throw new CustomException(ResultCode.CUSTOM_ERROR,
                        $"审批节点「{node.NodeName}」已设置驳回到指定节点，但未选择目标", null);
                if (node.RejectTargetNodeId.Value == node.NodeId)
                    throw new CustomException(ResultCode.CUSTOM_ERROR,
                        $"审批节点「{node.NodeName}」的驳回目标不能是自身", null);
                if (!byId.TryGetValue(node.RejectTargetNodeId.Value, out var target))
                    throw new CustomException(ResultCode.CUSTOM_ERROR,
                        $"审批节点「{node.NodeName}」的驳回目标不在本流程中", null);
                if (target.NodeType != (int)WfNodeType.Audit)
                    throw new CustomException(ResultCode.CUSTOM_ERROR,
                        $"审批节点「{node.NodeName}」的驳回目标必须是审批节点", null);
                if (target.NodeOrder >= node.NodeOrder)
                    throw new CustomException(ResultCode.CUSTOM_ERROR,
                        $"审批节点「{node.NodeName}」的驳回目标须为当前节点之前的审批节点", null);
            }
        }

        /// <summary>
        /// 提交前校验：link 为流程串联的唯一事实来源，故每个「非结束节点」必须至少有一条有效出边，
        /// 否则运行态会从该节点断链卡死。有效出边 = SourceNodeId &gt; 0 且 != TargetNodeId（与 InsertLinks 过滤口径一致）。
        /// 结束节点（NodeType=3）允许无出边。校验在事务外执行，避免脏数据进事务。
        /// </summary>
        private void ValidateLinks(List<WfFlowNodeDto> nodes, List<WfNodeLinkDto> links)
        {
            if (nodes == null || nodes.Count == 0) return;
            // 开始/结束节点由引擎隐式处理、不在 dto.Nodes。
            // 普通审批/抄送节点：无出边即视为流程终点（流向结束），允许（支持树形多叶子结构）；
            // 仅条件网关（菱形）必须至少有 2 条有效出边且至少 1 条带条件，否则分流无意义。
            foreach (var node in nodes)
            {
                if (node.NodeType == (int)Enum.WfNodeType.End) continue; // 结束节点无需出边
                // 条件网关（菱形）：必须有 ≥2 条出边且至少一条带条件，否则分流无意义
                if (node.NodeType == (int)Enum.WfNodeType.Condition)
                {
                    var outCount = links.Count(l => l.SourceNodeId == node.NodeId
                        && l.SourceNodeId != 0 && l.TargetNodeId != 0 && l.SourceNodeId != l.TargetNodeId);
                    var hasCond = links.Any(l => l.SourceNodeId == node.NodeId
                        && !string.IsNullOrWhiteSpace(l.ConditionJson));
                    if (outCount < 2 || !hasCond)
                        throw new CustomException(ResultCode.CUSTOM_ERROR,
                            $"条件网关「{node.NodeName}」至少需 2 条出边且至少 1 条带条件", null);
                }
                // 并行分叉网关(7)：需 ≥2 条出边（全部分支并发），否则并行无意义
                else if (node.NodeType == (int)Enum.WfNodeType.ParallelFork)
                {
                    var outCount = links.Count(l => l.SourceNodeId == node.NodeId
                        && l.SourceNodeId != 0 && l.TargetNodeId != 0 && l.SourceNodeId != l.TargetNodeId);
                    if (outCount < 2)
                        throw new CustomException(ResultCode.CUSTOM_ERROR,
                            $"并行分叉「{node.NodeName}」至少需 2 条出边（并行分支）", null);
                }
                // 并行汇聚网关(8)：需 ≥1 条入边（来自并行分支）汇聚；出边可空——汇聚后直接结束（流程终点）。
                // 结束节点由前端隐式处理（不进 dto.Nodes），并行汇聚若为流程最终汇聚点则无出边，
                // 引擎 ResolveNextNode 对无出边节点返回 null → 汇聚后 CompleteInstance 正常结束（与普通节点"无出边=终点"语义一致）。
                else if (node.NodeType == (int)Enum.WfNodeType.ParallelJoin)
                {
                    var inCount = links.Count(l => l.TargetNodeId == node.NodeId
                        && l.SourceNodeId != 0 && l.TargetNodeId != 0 && l.SourceNodeId != l.TargetNodeId);
                    if (inCount < 1)
                        throw new CustomException(ResultCode.CUSTOM_ERROR,
                            $"并行汇聚「{node.NodeName}」需至少 1 条入边（来自并行分支）", null);
                }
            }

            // 环检测：link 构成有向图，若存在环路（A→B→C→A）且环上节点为条件/抄送/空审批人这类"不落地待办即继续流转"的节点，
            // 引擎 ArriveNode 递归会无限加深 → StackOverflow。故在保存阶段用 DFS 三色标记拒绝含环的流程，从源头拦截坏流程。
            DetectCycle(nodes, links);
        }

        /// <summary>
        /// 有向图环检测（DFS 三色标记：0=未访问 1=访问中 2=已访问）。
        /// 仅考虑两端都指向本流程节点的边（前端新建节点常用负数临时 id，故不能按 &gt;0 过滤，须以 nodeIds 归属为准）；
        /// 自环（source==target）在 InsertLinks 已过滤，此处同样跳过。检测到任一后向边（回到访问中节点）即抛异常拒绝保存。
        /// </summary>
        private void DetectCycle(List<WfFlowNodeDto> nodes, List<WfNodeLinkDto> links)
        {
            if (nodes == null || nodes.Count == 0) return;
            var nodeIds = nodes.Select(n => n.NodeId).ToHashSet();
            // 邻接表：源节点Id → 去重后的目标节点Id（有效边）
            var adj = new Dictionary<long, List<long>>();
            foreach (var l in links)
            {
                if (l.SourceNodeId == l.TargetNodeId) continue; // 自环由 InsertLinks 过滤，此处跳过
                if (!nodeIds.Contains(l.SourceNodeId) || !nodeIds.Contains(l.TargetNodeId)) continue;
                if (!adj.TryGetValue(l.SourceNodeId, out var list)) { list = new List<long>(); adj[l.SourceNodeId] = list; }
                if (!list.Contains(l.TargetNodeId)) list.Add(l.TargetNodeId);
            }
            var state = new Dictionary<long, int>();
            foreach (var n in nodes) state[n.NodeId] = 0;

            foreach (var start in nodes)
            {
                if (state[start.NodeId] != 0) continue;
                var inStack = new HashSet<long>();
                if (DfsHasCycle(start.NodeId, adj, state, inStack, out var cycleNode))
                    throw new CustomException(ResultCode.CUSTOM_ERROR,
                        $"流程连线存在循环引用（含节点「{NodeNameOf(nodes, cycleNode)}」），引擎运行时会无限流转，请检查连线", null);
            }
        }

        /// <summary>
        /// DFS 递归检测从 <paramref name="id"/> 出发是否存在回到访问中节点的后向边；返回首个成环节点。
        /// </summary>
        private static bool DfsHasCycle(long id, Dictionary<long, List<long>> adj, Dictionary<long, int> state, HashSet<long> inStack, out long cycleNode)
        {
            cycleNode = 0;
            state[id] = 1; // 访问中
            inStack.Add(id);
            if (adj.TryGetValue(id, out var targets))
            {
                foreach (var t in targets)
                {
                    if (state[t] == 1) { cycleNode = t; return true; } // 后向边 → 成环
                    if (state[t] == 0 && DfsHasCycle(t, adj, state, inStack, out cycleNode)) return true;
                }
            }
            inStack.Remove(id);
            state[id] = 2; // 已访问
            return false;
        }

        private static string NodeNameOf(List<WfFlowNodeDto> nodes, long id)
        {
            var n = nodes.FirstOrDefault(x => x.NodeId == id);
            return n != null && !string.IsNullOrEmpty(n.NodeName) ? n.NodeName : id.ToString();
        }

        /// <summary>
        /// 写入连线：将 DTO 中的 SourceNodeId/TargetNodeId 按 <paramref name="nodeMap"/> 重映射为新建节点的真实 Id 后落库。
        /// nodeMap 为「客户端节点Id → 新 NodeId」映射，由 InsertNodes 返回；复制场景不走这里，见 CloneLinksToNewFlow。
        ///
        /// 落库前过滤脏数据：两端必须 &gt; 0 且不能自环（自环对引擎无意义且会引发死循环）。
        /// 未命中 nodeMap 的一端保留 DTO 原值，前端新增节点用的是负数临时 id，因此会一并被 &gt; 0 过滤掉。
        /// 无连线或过滤后为空则空操作。
        /// </summary>
        private void InsertLinks(long flowId, List<WfNodeLinkDto> links, string userName, Dictionary<long, long> nodeMap)
        {
            if (links == null || links.Count == 0) return;
            var entities = links
                .Select(l => new WfNodeLink
                {
                    FlowId = flowId,
                    SourceNodeId = nodeMap.TryGetValue(l.SourceNodeId, out var s) ? s : l.SourceNodeId,
                    TargetNodeId = nodeMap.TryGetValue(l.TargetNodeId, out var t) ? t : l.TargetNodeId,
                    ConditionJson = l.ConditionJson,
                    Sort = l.Sort,
                    Create_by = userName,
                    Create_time = DateTime.Now
                })
                .Where(l => l.SourceNodeId > 0 && l.TargetNodeId > 0 && l.SourceNodeId != l.TargetNodeId)
                .ToList();
            if (entities.Count == 0) return;
            Context.Insertable(entities).ExecuteCommand();
        }

        /// <summary>
        /// 复制源 FlowId 的连线到新 FlowId，按 nodeMap（源 NodeId → 新 NodeId）重映射源/目标节点。
        /// 同样过滤未命中映射 / 端点为 0 / 自环。无源连线或空映射时跳过。
        /// </summary>
        private void CloneLinksToNewFlow(long srcFlowId, long newFlowId, Dictionary<long, long> nodeMap, string userName)
        {
            var srcLinks = GetNodeLinks(srcFlowId);
            if (srcLinks.Count == 0) return;
            var entities = srcLinks
                .Select(l => new WfNodeLink
                {
                    FlowId = newFlowId,
                    SourceNodeId = nodeMap.TryGetValue(l.SourceNodeId, out var s) ? s : l.SourceNodeId,
                    TargetNodeId = nodeMap.TryGetValue(l.TargetNodeId, out var t) ? t : l.TargetNodeId,
                    ConditionJson = l.ConditionJson,
                    Sort = l.Sort,
                    Create_by = userName,
                    Create_time = DateTime.Now
                })
                .Where(l => l.SourceNodeId > 0 && l.TargetNodeId > 0 && l.SourceNodeId != l.TargetNodeId)
                .ToList();
            if (entities.Count == 0) return;
            Context.Insertable(entities).ExecuteCommand();
        }

        #endregion

        #region 私有辅助 —— 定义/节点复制事务

        /// <summary>
        /// 复制源定义到新 FlowId（含节点）。
        ///
        /// 流转图：
        /// <code>
        ///   CloneDefAndNodes
        ///        │
        ///        ├─ 取源（GetActiveDef，null → CustomException）
        ///        │
        ///        ├─ UseTran
        ///        │     │
        ///        │     ├─ defFactory(src) 构造新定义
        ///        │     ├─ InsertReturnEntity（新 FlowId）
        ///        │     └─ CloneNodesToNewFlow
        ///        │
        ///        └─ 返回 newId
        /// </code>
        /// </summary>
        private long CloneDefAndNodes(long srcFlowId, Func<WfFlowDefinition, WfFlowDefinition> defFactory, string errorLabel, string userName)
        {
            var src = GetActiveDef(srcFlowId)
                ?? throw new CustomException(ResultCode.CUSTOM_ERROR, "流程定义不存在", null);

            long newId = 0;
            var result = UseTran(() =>
            {
                var copy = defFactory(src);
                copy = InsertReturnEntity(copy) ?? throw new CustomException(errorLabel);
                newId = copy.FlowId;
                var nodeMap = CloneNodesToNewFlow(srcFlowId, newId, userName);
                CloneLinksToNewFlow(srcFlowId, newId, nodeMap, userName);
            });
            if (!result.IsSuccess)
                throw new CustomException(ResultCode.CUSTOM_ERROR, errorLabel, result.ErrorMessage);
            return newId;
        }

        #endregion

        #region 私有辅助 —— 副本编码生成（带冲突重试）

        // FlowCode 列在数据库侧无唯一约束（仅 Length=64 NOTNULL），
        // 并发 Copy 时两个事务可能都读到同一份"已存在编码"集合并选中同一候选，
        // 导致后插入的版本拿到重复 FlowCode。本方法通过循环最多 999 次避让，
        // 但**真正的并发安全应依赖数据库唯一索引**，超出本服务范围。
        private const int MaxCopyCodeRetry = 999;

        /// <summary>
        /// 生成不冲突的副本编码：原编码_copy，若已存在则 _copy2 / _copy3 …
        /// </summary>
        private string GenCopyCode(string baseCode)
        {
            var prefix = $"{baseCode}_copy";
            for (var i = 2; i <= MaxCopyCodeRetry; i++)
            {
                var candidate = i == 2 ? prefix : $"{baseCode}_copy{i}";
                var exists = Context.Queryable<WfFlowDefinition>()
                    .Where(f => f.IsDelete == 0 && f.FlowCode == candidate)
                    .Any();
                if (!exists) return candidate;
            }
            return $"{baseCode}_copy_{DateTime.Now:HHmmssfff}"; // 极端并发兜底
        }

        #endregion

        #region 私有辅助 —— 列表查询条件

        private static Expressionable<WfFlowDefinition> QueryExp(WfFlowDefinitionQueryDto parm)
        {
            var predicate = Expressionable.Create<WfFlowDefinition>();
            predicate = predicate.AndIF(!string.IsNullOrEmpty(parm.FlowName), it => it.FlowName.Contains(parm.FlowName));
            predicate = predicate.AndIF(parm.Status != null, it => it.Status == parm.Status);
            predicate = predicate.AndIF(parm.IsDraft != null, it => it.IsDraft == parm.IsDraft);
            // 软删除过滤：列表只展示未删除的定义
            predicate = predicate.And(it => it.IsDelete == 0);
            return predicate;
        }

        #endregion
    }
}
