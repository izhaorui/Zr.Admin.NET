using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;
using ZR.Workflow.Enum;
using ZR.Workflow.Model;
using ZR.Workflow.Model.Dto;
using ZR.Workflow.Model.Topology;

namespace ZR.Tests;

public class WfFlowGraphCheckerTests
{
	private const string CondAmountGt10000 = "{\"field\":\"amount\",\"op\":3,\"value\":\"10000\"}";

	private static WfFlowNode Node(long id, string name, int order, WfNodeType type = WfNodeType.Audit)
	{
		return new WfFlowNode
		{
			NodeId = id,
			FlowId = 1L,
			NodeName = name,
			NodeType = (int)type,
			NodeOrder = order
		};
	}

	private static WfNodeLink Link(long source, long target, int sort = 1, string conditionJson = null)
	{
		return new WfNodeLink
		{
			FlowId = 1L,
			SourceNodeId = source,
			TargetNodeId = target,
			Sort = sort,
			ConditionJson = conditionJson
		};
	}

	private static bool Has(WfFlowCheckResultDto r, string code)
	{
		return r.Errors.Concat(r.Warnings).Any((WfFlowCheckIssueDto i) => i.Code == code);
	}

	[Fact]
	public void 条件网关只有条件分支_无默认分支_应告警但不阻断()
	{
		List<WfFlowNode> nodes = new List<WfFlowNode>
		{
			Node(1L, "申请", 1),
			Node(2L, "条件网关", 2, WfNodeType.Condition),
			Node(3L, "主管审批", 3)
		};
		List<WfNodeLink> links = new List<WfNodeLink>
		{
			Link(1L, 2L),
			Link(2L, 3L, 1, "{\"field\":\"amount\",\"op\":3,\"value\":\"10000\"}")
		};
		WfFlowCheckResultDto wfFlowCheckResultDto = WfFlowGraphChecker.Check(1L, "测试流程", nodes, links);
		Assert.True(wfFlowCheckResultDto.Pass, "无默认分支属风险提示，不应阻断发布");
		Assert.True(Has(wfFlowCheckResultDto, "NO_DEFAULT_BRANCH"));
		Assert.Empty(wfFlowCheckResultDto.Errors);
	}

	[Fact]
	public void 条件网关无任何出边_应报错阻断()
	{
		List<WfFlowNode> nodes = new List<WfFlowNode>
		{
			Node(1L, "申请", 1),
			Node(2L, "条件网关", 2, WfNodeType.Condition)
		};
		List<WfNodeLink> links = new List<WfNodeLink> { Link(1L, 2L) };
		WfFlowCheckResultDto wfFlowCheckResultDto = WfFlowGraphChecker.Check(1L, "测试流程", nodes, links);
		Assert.False(wfFlowCheckResultDto.Pass);
		Assert.Contains((IEnumerable<WfFlowCheckIssueDto>)wfFlowCheckResultDto.Errors, (Predicate<WfFlowCheckIssueDto>)((WfFlowCheckIssueDto i) => i.Code == "NO_OUT_LINK" && i.NodeId == 2));
	}

	[Fact]
	public void 连线目标不属于本流程_应报断链错误()
	{
		List<WfFlowNode> nodes = new List<WfFlowNode> { Node(1L, "申请", 1) };
		List<WfNodeLink> links = new List<WfNodeLink> { Link(1L, 99L) };
		WfFlowCheckResultDto wfFlowCheckResultDto = WfFlowGraphChecker.Check(1L, "测试流程", nodes, links);
		Assert.False(wfFlowCheckResultDto.Pass);
		Assert.Contains((IEnumerable<WfFlowCheckIssueDto>)wfFlowCheckResultDto.Errors, (Predicate<WfFlowCheckIssueDto>)((WfFlowCheckIssueDto i) => i.Code == "BROKEN_LINK"));
	}

	[Fact]
	public void 条件JSON非法_应报条件配置错误()
	{
		List<WfFlowNode> nodes = new List<WfFlowNode>
		{
			Node(1L, "申请", 1),
			Node(2L, "条件网关", 2, WfNodeType.Condition),
			Node(3L, "主管审批", 3)
		};
		List<WfNodeLink> links = new List<WfNodeLink>
		{
			Link(1L, 2L),
			Link(2L, 3L, 1, "{ not json }")
		};
		WfFlowCheckResultDto wfFlowCheckResultDto = WfFlowGraphChecker.Check(1L, "测试流程", nodes, links);
		Assert.False(wfFlowCheckResultDto.Pass);
		Assert.Contains((IEnumerable<WfFlowCheckIssueDto>)wfFlowCheckResultDto.Errors, (Predicate<WfFlowCheckIssueDto>)((WfFlowCheckIssueDto i) => i.Code == "CONDITION_ERROR"));
	}

	[Fact]
	public void 同一网关出边条件完全相同_应提示重复()
	{
		List<WfFlowNode> nodes = new List<WfFlowNode>
		{
			Node(1L, "申请", 1),
			Node(2L, "条件网关", 2, WfNodeType.Condition),
			Node(3L, "主管审批", 3),
			Node(4L, "总监审批", 4)
		};
		List<WfNodeLink> links = new List<WfNodeLink>
		{
			Link(1L, 2L),
			Link(2L, 3L, 1, "{\"field\":\"amount\",\"op\":3,\"value\":\"10000\"}"),
			Link(2L, 4L, 2, "{\"field\":\"amount\",\"op\":3,\"value\":\"10000\"}")
		};
		WfFlowCheckResultDto r = WfFlowGraphChecker.Check(1L, "测试流程", nodes, links);
		Assert.True(Has(r, "DUPLICATE_CONDITION"));
	}

	[Fact]
	public void And条件自相矛盾_应提示永远无法命中()
	{
		List<WfFlowNode> nodes = new List<WfFlowNode>
		{
			Node(1L, "申请", 1),
			Node(2L, "条件网关", 2, WfNodeType.Condition),
			Node(3L, "主管审批", 3)
		};
		string conditionJson = "{\"logic\":\"and\",\"conditions\":[{\"field\":\"amount\",\"op\":4,\"value\":\"10000\"},{\"field\":\"amount\",\"op\":1,\"value\":\"5000\"}]}";
		List<WfNodeLink> links = new List<WfNodeLink>
		{
			Link(1L, 2L),
			Link(2L, 3L, 1, conditionJson)
		};
		WfFlowCheckResultDto r = WfFlowGraphChecker.Check(1L, "测试流程", nodes, links);
		Assert.True(Has(r, "CONTRADICTORY_CONDITION"));
	}

	[Fact]
	public void 不可达节点汇入并行汇聚_应提示会卡在汇聚()
	{
		List<WfFlowNode> nodes = new List<WfFlowNode>
		{
			Node(1L, "申请", 1),
			Node(2L, "游离审批", 2),
			Node(3L, "汇聚", 3, WfNodeType.ParallelJoin)
		};
		List<WfNodeLink> links = new List<WfNodeLink>
		{
			Link(1L, 3L),
			Link(2L, 3L, 2)
		};
		WfFlowCheckResultDto wfFlowCheckResultDto = WfFlowGraphChecker.Check(1L, "测试流程", nodes, links);
		Assert.True(Has(wfFlowCheckResultDto, "UNREACHABLE_NODE"));
		Assert.Contains((IEnumerable<WfFlowCheckIssueDto>)wfFlowCheckResultDto.Warnings, (Predicate<WfFlowCheckIssueDto>)((WfFlowCheckIssueDto i) => i.Code == "UNREACHABLE_NODE" && i.NodeId == 2 && i.Message.Contains("汇聚")));
	}

	[Fact]
	public void 全部可行走的图_应通过且无错误()
	{
		List<WfFlowNode> nodes = new List<WfFlowNode>
		{
			Node(1L, "申请", 1),
			Node(2L, "条件网关", 2, WfNodeType.Condition),
			Node(3L, "主管审批", 3),
			Node(4L, "直属领导审批", 4)
		};
		List<WfNodeLink> links = new List<WfNodeLink>
		{
			Link(1L, 2L),
			Link(2L, 3L, 1, "{\"field\":\"amount\",\"op\":3,\"value\":\"10000\"}"),
			Link(2L, 4L, 2)
		};
		WfFlowCheckResultDto wfFlowCheckResultDto = WfFlowGraphChecker.Check(1L, "测试流程", nodes, links);
		Assert.True(wfFlowCheckResultDto.Pass);
		Assert.Empty(wfFlowCheckResultDto.Errors);
		Assert.Empty(wfFlowCheckResultDto.Warnings);
	}
}
