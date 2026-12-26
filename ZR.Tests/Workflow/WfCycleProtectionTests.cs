using System.Collections.Generic;
using Infrastructure;
using Moq;
using Xunit;
using ZR.ServiceCore.Email;
using ZR.ServiceCore.Services;
using ZR.ServiceCore.Sms;
using ZR.Workflow.Model;
using ZR.Workflow.Model.Dto;
using ZR.Workflow.Service;
using ZR.Workflow.Service.IService;

namespace ZR.Tests;

[Collection("WfTests")]
public class WfCycleProtectionTests
{
	private readonly WfTestDb _db;

	private readonly WfFlowDefinitionService _svc;

	private readonly WfEngineService _engine;

	public WfCycleProtectionTests(WfTestDb db)
	{
		_db = db;
		_db.Ensure();
		_db.Clean();
		_db.EnsureUsers("alice");
		_svc = new WfFlowDefinitionService();
		_engine = new WfEngineService(Mock.Of<ISysUserMsgService>(), Mock.Of<IWfWebhookService>(), Mock.Of<IWfAiService>(), Mock.Of<ISmsSender>(), Mock.Of<IEmailSendService>());
	}

	[Fact]
	public void Add_连线成环_保存被拒绝()
	{
		WfFlowNodeDto item = new WfFlowNodeDto
		{
			NodeId = -1L,
			NodeName = "A",
			NodeType = 1,
			ApproverType = 0,
			ApproverId = _db.Uids("alice"),
			NodeOrder = 1
		};
		WfFlowNodeDto item2 = new WfFlowNodeDto
		{
			NodeId = -2L,
			NodeName = "B",
			NodeType = 1,
			ApproverType = 0,
			ApproverId = _db.Uids("alice"),
			NodeOrder = 2
		};
		WfFlowNodeDto item3 = new WfFlowNodeDto
		{
			NodeId = -3L,
			NodeName = "C",
			NodeType = 1,
			ApproverType = 0,
			ApproverId = _db.Uids("alice"),
			NodeOrder = 3
		};
		WfFlowDefinitionDto dto = new WfFlowDefinitionDto
		{
			FlowCode = "CYCLEDEF",
			FlowName = "循环定义",
			Nodes = new List<WfFlowNodeDto> { item, item2, item3 },
			NodeLinks = new List<WfNodeLinkDto>
			{
				new WfNodeLinkDto
				{
					SourceNodeId = -1L,
					TargetNodeId = -2L
				},
				new WfNodeLinkDto
				{
					SourceNodeId = -2L,
					TargetNodeId = -3L
				},
				new WfNodeLinkDto
				{
					SourceNodeId = -3L,
					TargetNodeId = -1L
				}
			}
		};
		CustomException ex = Assert.Throws<CustomException>(() => _svc.Add(dto));
		Assert.Contains("循环", ex.Message);
	}

	[Fact]
	public void Add_无环线性流程_正常保存()
	{
		WfFlowNodeDto item = new WfFlowNodeDto
		{
			NodeId = -1L,
			NodeName = "A",
			NodeType = 1,
			ApproverType = 0,
			ApproverId = _db.Uids("alice"),
			NodeOrder = 1
		};
		WfFlowNodeDto item2 = new WfFlowNodeDto
		{
			NodeId = -2L,
			NodeName = "B",
			NodeType = 1,
			ApproverType = 0,
			ApproverId = _db.Uids("alice"),
			NodeOrder = 2
		};
		WfFlowDefinitionDto dto = new WfFlowDefinitionDto
		{
			FlowCode = "ACYCLIC",
			FlowName = "无环线性",
			Nodes = new List<WfFlowNodeDto> { item, item2 },
			NodeLinks = new List<WfNodeLinkDto>
			{
				new WfNodeLinkDto
				{
					SourceNodeId = -1L,
					TargetNodeId = -2L
				}
			}
		};
		WfFlowDefinition wfFlowDefinition = _svc.Add(dto);
		Assert.True(wfFlowDefinition.FlowId > 0);
	}

	[Fact]
	public void Start_含环且节点自动跳过_递归深度超限抛异常终止()
	{
		long flowId = _db.AddDefinition("CYCLERUN", "运行时循环");
		long num = _db.AddNode(flowId, "A", 1, 0, "", 1);
		long num2 = _db.AddNode(flowId, "B", 1, 0, "", 2);
		long num3 = _db.AddNode(flowId, "C", 1, 0, "", 3);
		_db.AddLink(flowId, num, num2);
		_db.AddLink(flowId, num2, num3);
		_db.AddLink(flowId, num3, num);
		CustomException ex = Assert.Throws<CustomException>(() => _engine.Start(new WfFlowInstance
		{
			FlowId = flowId,
			Title = "t",
			ApplyUser = "alice",
			ApplyUserId = _db.Uid("alice")
		}));
		Assert.Contains("发起申请失败", ex.Message);
	}
}
