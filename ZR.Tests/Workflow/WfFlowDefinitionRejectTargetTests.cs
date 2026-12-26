using System.Collections.Generic;
using System.Linq;
using Infrastructure;
using Xunit;
using ZR.Workflow.Model;
using ZR.Workflow.Model.Dto;
using ZR.Workflow.Service;

namespace ZR.Tests;

[Collection("WfTests")]
public class WfFlowDefinitionRejectTargetTests
{
	private readonly WfTestDb _db;

	private readonly WfFlowDefinitionService _svc;

	public WfFlowDefinitionRejectTargetTests(WfTestDb db)
	{
		_db = db;
		_db.Ensure();
		_db.Clean();
		_db.EnsureUsers("alice", "bob");
		_svc = new WfFlowDefinitionService();
	}

	[Fact]
	public void Add_策略2驳回目标为新建节点负数临时Id_保存后重映射为真实主键()
	{
		WfFlowNodeDto item = new WfFlowNodeDto
		{
			NodeId = -1L,
			NodeName = "初审",
			NodeType = 1,
			ApproverType = 0,
			ApproverId = _db.Uids("bob"),
			NodeOrder = 1
		};
		WfFlowNodeDto item2 = new WfFlowNodeDto
		{
			NodeId = -2L,
			NodeName = "复审",
			NodeType = 1,
			ApproverType = 0,
			ApproverId = _db.Uids("alice"),
			NodeOrder = 2,
			RejectStrategy = 2,
			RejectTargetNodeId = -1L
		};
		WfFlowDefinitionDto dto = new WfFlowDefinitionDto
		{
			FlowCode = "REJECTMAP",
			FlowName = "驳回目标重映射",
			Nodes = new List<WfFlowNodeDto> { item, item2 },
			NodeLinks = new List<WfNodeLinkDto>
			{
				new WfNodeLinkDto
				{
					FlowId = 0L,
					SourceNodeId = -1L,
					TargetNodeId = -2L
				}
			}
		};
		WfFlowDefinition def = _svc.Add(dto);
		Assert.True(def.FlowId > 0);
		List<WfFlowNode> source = (from n in _db.Db.Queryable<WfFlowNode>()
			where n.FlowId == def.FlowId
			select n).ToList();
		WfFlowNode wfFlowNode = source.Single((WfFlowNode n) => n.NodeName == "初审");
		WfFlowNode wfFlowNode2 = source.Single((WfFlowNode n) => n.NodeName == "复审");
		Assert.True(wfFlowNode.NodeId > 0);
		Assert.True(wfFlowNode2.NodeId > 0);
		Assert.NotEqual(wfFlowNode.NodeId, wfFlowNode2.NodeId);
		WfNodeLink wfNodeLink = _db.Db.Queryable<WfNodeLink>().Single((WfNodeLink l) => l.FlowId == def.FlowId);
		Assert.Equal(wfFlowNode.NodeId, wfNodeLink.SourceNodeId);
		Assert.Equal(wfFlowNode2.NodeId, wfNodeLink.TargetNodeId);
		Assert.Equal(wfFlowNode.NodeId, wfFlowNode2.RejectTargetNodeId);
		Assert.NotEqual(-1L, wfFlowNode2.RejectTargetNodeId);
		Assert.Equal(2, wfFlowNode2.RejectStrategy);
	}

	private static WfFlowDefinitionDto SingleNodeStrategy2Dto(string code, long nodeId, long? targetId)
	{
		WfFlowNodeDto item = new WfFlowNodeDto
		{
			NodeId = nodeId,
			NodeName = "审批",
			NodeType = 1,
			ApproverType = 0,
			ApproverId = "1",
			NodeOrder = 1,
			RejectStrategy = 2,
			RejectTargetNodeId = targetId
		};
		return new WfFlowDefinitionDto
		{
			FlowCode = code,
			FlowName = code,
			Nodes = new List<WfFlowNodeDto> { item },
			NodeLinks = new List<WfNodeLinkDto>()
		};
	}

	[Fact]
	public void Add_策略2未选择目标节点_保存被拒()
	{
		CustomException ex = Assert.Throws<CustomException>(() => _svc.Add(SingleNodeStrategy2Dto("REJNOTARGET", -1L, null)));
		Assert.Contains("未选择目标", ex.Message);
	}

	[Fact]
	public void Add_策略2目标为自身_保存被拒()
	{
		CustomException ex = Assert.Throws<CustomException>(() => _svc.Add(SingleNodeStrategy2Dto("REJSELF", -1L, -1L)));
		Assert.Contains("不能是自身", ex.Message);
	}

	[Fact]
	public void Add_策略2目标不在本流程_保存被拒()
	{
		CustomException ex = Assert.Throws<CustomException>(() => _svc.Add(SingleNodeStrategy2Dto("REJECTORPHAN", -1L, -99L)));
		Assert.Contains("不在本流程", ex.Message);
	}

	[Fact]
	public void Add_策略2目标非审批节点_保存被拒()
	{
		WfFlowNodeDto item = new WfFlowNodeDto
		{
			NodeId = -1L,
			NodeName = "审批",
			NodeType = 1,
			ApproverType = 0,
			ApproverId = _db.Uids("bob"),
			NodeOrder = 2,
			RejectStrategy = 2,
			RejectTargetNodeId = -2L
		};
		WfFlowNodeDto item2 = new WfFlowNodeDto
		{
			NodeId = -2L,
			NodeName = "抄送",
			NodeType = 2,
			ApproverType = 0,
			ApproverId = _db.Uids("alice"),
			NodeOrder = 1
		};
		WfFlowDefinitionDto dto = new WfFlowDefinitionDto
		{
			FlowCode = "REJNONAUDIT",
			FlowName = "驳回目标非审批",
			Nodes = new List<WfFlowNodeDto> { item, item2 },
			NodeLinks = new List<WfNodeLinkDto>()
		};
		CustomException ex = Assert.Throws<CustomException>(() => _svc.Add(dto));
		Assert.Contains("必须是审批节点", ex.Message);
	}

	[Fact]
	public void Add_策略2目标在当前节点之后_保存被拒()
	{
		WfFlowNodeDto item = new WfFlowNodeDto
		{
			NodeId = -1L,
			NodeName = "前置审批",
			NodeType = 1,
			ApproverType = 0,
			ApproverId = _db.Uids("bob"),
			NodeOrder = 1,
			RejectStrategy = 2,
			RejectTargetNodeId = -2L
		};
		WfFlowNodeDto item2 = new WfFlowNodeDto
		{
			NodeId = -2L,
			NodeName = "后置审批",
			NodeType = 1,
			ApproverType = 0,
			ApproverId = _db.Uids("alice"),
			NodeOrder = 2
		};
		WfFlowDefinitionDto dto = new WfFlowDefinitionDto
		{
			FlowCode = "REJFORWARD",
			FlowName = "驳回目标在其后",
			Nodes = new List<WfFlowNodeDto> { item, item2 },
			NodeLinks = new List<WfNodeLinkDto>()
		};
		CustomException ex = Assert.Throws<CustomException>(() => _svc.Add(dto));
		Assert.Contains("之前的审批节点", ex.Message);
	}
}
