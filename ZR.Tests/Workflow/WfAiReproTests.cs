using System;
using System.Collections.Generic;
using System.Reflection;
using Xunit;
using ZR.Workflow.Model.Dto;
using ZR.Workflow.Service;

namespace ZR.Tests;

public class WfAiReproTests
{
	private static readonly MethodInfo NormalizeResult = typeof(WfAiService).GetMethod("NormalizeResult", BindingFlags.Static | BindingFlags.NonPublic);

	private static readonly MethodInfo ValidateWorkflow = typeof(WfAiService).GetMethod("ValidateWorkflow", BindingFlags.Static | BindingFlags.NonPublic);

	private static WfAiGenerateResultDto MakeR2()
	{
		List<WfAiNodeDto> nodes = new List<WfAiNodeDto>
		{
			new WfAiNodeDto
			{
				NodeType = 1,
				NodeName = "部门负责人"
			},
			new WfAiNodeDto
			{
				NodeType = 4,
				NodeName = "金额判断"
			},
			new WfAiNodeDto
			{
				NodeType = 1,
				NodeName = "部门总监1"
			},
			new WfAiNodeDto
			{
				NodeType = 1,
				NodeName = "财务1"
			},
			new WfAiNodeDto
			{
				NodeType = 1,
				NodeName = "部门总监2"
			},
			new WfAiNodeDto
			{
				NodeType = 1,
				NodeName = "财务2"
			},
			new WfAiNodeDto
			{
				NodeType = 7,
				NodeName = "法务财务并行分叉",
				ParallelGroup = 1
			},
			new WfAiNodeDto
			{
				NodeType = 1,
				NodeName = "法务",
				ParallelGroup = 1
			},
			new WfAiNodeDto
			{
				NodeType = 1,
				NodeName = "财务",
				ParallelGroup = 1
			},
			new WfAiNodeDto
			{
				NodeType = 8,
				NodeName = "并行汇聚",
				ParallelGroup = 1
			},
			new WfAiNodeDto
			{
				NodeType = 1,
				NodeName = "分管副总1"
			},
			new WfAiNodeDto
			{
				NodeType = 1,
				NodeName = "总经理1"
			},
			new WfAiNodeDto
			{
				NodeType = 1,
				NodeName = "分管副总2"
			},
			new WfAiNodeDto
			{
				NodeType = 1,
				NodeName = "总经理2"
			},
			new WfAiNodeDto
			{
				NodeType = 2,
				NodeName = "抄送申请人1"
			},
			new WfAiNodeDto
			{
				NodeType = 2,
				NodeName = "抄送申请人2"
			},
			new WfAiNodeDto
			{
				NodeType = 2,
				NodeName = "抄送部门负责人"
			}
		};
		Func<int, int, string, int, string, WfAiLinkDto> func = (int s, int t, string f, int o, string v) => new WfAiLinkDto
		{
			SourceIndex = s,
			TargetIndex = t,
			Field = f,
			Op = o,
			Value = v
		};
		List<WfAiLinkDto> links = new List<WfAiLinkDto>
		{
			func(0, 1, "", 0, ""),
			func(1, 2, "amount", 1, "50000"),
			func(1, 4, "amount", 4, "50000"),
			func(1, 6, "amount", 4, "200000"),
			func(2, 3, "", 0, ""),
			func(3, 6, "", 0, ""),
			func(4, 5, "", 0, ""),
			func(5, 6, "", 0, ""),
			func(6, 7, "", 0, ""),
			func(6, 8, "", 0, ""),
			func(7, 9, "", 0, ""),
			func(8, 9, "", 0, ""),
			func(9, 10, "", 0, ""),
			func(10, 11, "", 0, ""),
			func(10, 13, "", 0, ""),
			func(11, 12, "", 0, ""),
			func(12, 15, "", 0, ""),
			func(13, 15, "", 0, ""),
			func(15, 16, "", 0, ""),
			func(15, 17, "", 0, "")
		};
		return new WfAiGenerateResultDto
		{
			Nodes = nodes,
			Links = links
		};
	}

	[Fact]
	public void Repro_R2_SharedNode()
	{
		WfAiGenerateResultDto wfAiGenerateResultDto = MakeR2();
		Console.WriteLine($"=== R2 原始：节点数={wfAiGenerateResultDto.Nodes.Count}, 连线数={wfAiGenerateResultDto.Links.Count}");
		foreach (WfAiLinkDto link in wfAiGenerateResultDto.Links)
		{
			Console.WriteLine($"  link {link.SourceIndex}->{link.TargetIndex} field={link.Field} op={link.Op} val={link.Value}");
		}
		NormalizeResult.Invoke(null, new object[1] { wfAiGenerateResultDto });
		Console.WriteLine($"=== NormalizeResult 后：节点数={wfAiGenerateResultDto.Nodes.Count}, 连线数={wfAiGenerateResultDto.Links.Count}");
		for (int i = 0; i < wfAiGenerateResultDto.Nodes.Count; i++)
		{
			Console.WriteLine($"  N{i} [{wfAiGenerateResultDto.Nodes[i].NodeName}] type={wfAiGenerateResultDto.Nodes[i].NodeType} pg={wfAiGenerateResultDto.Nodes[i].ParallelGroup}");
		}
		foreach (WfAiLinkDto link2 in wfAiGenerateResultDto.Links)
		{
			Console.WriteLine($"  L {link2.SourceIndex}->{link2.TargetIndex} f={link2.Field} op={link2.Op} v={link2.Value}");
		}
		List<string> list = (List<string>)ValidateWorkflow.Invoke(null, new object[1] { wfAiGenerateResultDto });
		Console.WriteLine($"=== 校验错误数={list.Count}");
		foreach (string item in list)
		{
			Console.WriteLine("  ERROR: " + item);
		}
		Assert.Equal(0, list.Count);
	}

	private static WfAiGenerateResultDto MakeR1()
	{
		List<WfAiNodeDto> nodes = new List<WfAiNodeDto>
		{
			new WfAiNodeDto
			{
				NodeType = 1,
				NodeName = "部门负责人"
			},
			new WfAiNodeDto
			{
				NodeType = 4,
				NodeName = "金额判断"
			},
			new WfAiNodeDto
			{
				NodeType = 1,
				NodeName = "部门总监1"
			},
			new WfAiNodeDto
			{
				NodeType = 1,
				NodeName = "财务1"
			},
			new WfAiNodeDto
			{
				NodeType = 1,
				NodeName = "部门总监2"
			},
			new WfAiNodeDto
			{
				NodeType = 1,
				NodeName = "财务2"
			},
			new WfAiNodeDto
			{
				NodeType = 7,
				NodeName = "法务财务并行分叉",
				ParallelGroup = 1
			},
			new WfAiNodeDto
			{
				NodeType = 1,
				NodeName = "法务",
				ParallelGroup = 1
			},
			new WfAiNodeDto
			{
				NodeType = 1,
				NodeName = "财务",
				ParallelGroup = 1
			},
			new WfAiNodeDto
			{
				NodeType = 8,
				NodeName = "并行汇聚",
				ParallelGroup = 1
			},
			new WfAiNodeDto
			{
				NodeType = 1,
				NodeName = "分管副总1"
			},
			new WfAiNodeDto
			{
				NodeType = 1,
				NodeName = "总经理1"
			},
			new WfAiNodeDto
			{
				NodeType = 1,
				NodeName = "分管副总2"
			},
			new WfAiNodeDto
			{
				NodeType = 1,
				NodeName = "总经理2"
			},
			new WfAiNodeDto
			{
				NodeType = 2,
				NodeName = "抄送申请人"
			},
			new WfAiNodeDto
			{
				NodeType = 2,
				NodeName = "抄送部门负责人"
			}
		};
		Func<int, int, string, int, string, WfAiLinkDto> func = (int s, int t, string f, int o, string v) => new WfAiLinkDto
		{
			SourceIndex = s,
			TargetIndex = t,
			Field = f,
			Op = o,
			Value = v
		};
		List<WfAiLinkDto> links = new List<WfAiLinkDto>
		{
			func(0, 1, "", 0, ""),
			func(1, 2, "amount", 1, "50000"),
			func(1, 4, "amount", 4, "50000"),
			func(1, 6, "amount", 4, "200000"),
			func(2, 3, "", 0, ""),
			func(3, 6, "", 0, ""),
			func(4, 5, "", 0, ""),
			func(5, 6, "", 0, ""),
			func(6, 7, "", 0, ""),
			func(6, 8, "", 0, ""),
			func(7, 9, "", 0, ""),
			func(8, 9, "", 0, ""),
			func(9, 10, "", 0, ""),
			func(10, 11, "", 0, ""),
			func(10, 13, "", 0, ""),
			func(11, 12, "", 0, ""),
			func(12, 14, "", 0, ""),
			func(13, 14, "", 0, ""),
			func(14, 15, "", 0, ""),
			func(15, 16, "", 0, "")
		};
		List<WfAiFormFieldDto> formItems = new List<WfAiFormFieldDto>
		{
			new WfAiFormFieldDto
			{
				Field = "amount",
				Label = "合同金额",
				Type = "number",
				Required = true,
				Options = ""
			}
		};
		return new WfAiGenerateResultDto
		{
			Nodes = nodes,
			Links = links,
			FormItems = formItems
		};
	}

	[Fact]
	public void Repro_R1_SharedNode()
	{
		WfAiGenerateResultDto wfAiGenerateResultDto = MakeR1();
		NormalizeResult.Invoke(null, new object[1] { wfAiGenerateResultDto });
		List<string> list = (List<string>)ValidateWorkflow.Invoke(null, new object[1] { wfAiGenerateResultDto });
		Console.WriteLine($"=== R1 校验错误数={list.Count}");
		foreach (string item in list)
		{
			Console.WriteLine("  ERROR: " + item);
		}
		Assert.Equal(0, list.Count);
	}
}
