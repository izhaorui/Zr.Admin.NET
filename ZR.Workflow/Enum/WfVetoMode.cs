namespace ZR.Workflow.Enum
{
    /// <summary>
    /// 否决模式（节点级配置，对应 wf_flow_node.VetoMode）。用于在"会签/比例会签"中区分
    /// 「一票否决」与「按比例容忍驳回票」两种业务语义。
    ///
    /// - <see cref="Veto"/>（0，默认）：任一审批人驳回即整节点驳回，按节点 RejectStrategy 处理（原有行为）。
    /// - <see cref="RatioTolerate"/>（1）：驳回票不立即否决。只要剩余的未处理审批人仍可能让节点达到
    ///   <see cref="Model.WfFlowNode.PassRatio"/> 通过比例，该审批人记否决票（任务 Done + Action=Reject），
    ///   节点继续等待其余审批人；始终达不到比例时才整节点驳回。
    ///   仅对比例会签(<see cref="WfSignType.Percent"/>)生效；会签/依次/或签配置为 1 时等同 <see cref="Veto"/>
    ///   （100% 通过率下驳回即无容忍空间）。
    ///
    /// 超时自动驳回（WfTimeoutAction=2）属显式配置动作，不受本模式影响，仍按一票否决处理。
    /// </summary>
    public enum WfVetoMode
    {
        /// <summary>一票否决：任一驳回即整节点驳回（默认）</summary>
        Veto = 0,
        /// <summary>比例容忍：仍可能达到通过比例时，驳回票不否决节点</summary>
        RatioTolerate = 1
    }
}