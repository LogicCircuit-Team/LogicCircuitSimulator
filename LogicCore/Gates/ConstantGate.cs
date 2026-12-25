using LogicCore.Core;

namespace LogicCore.Gates;

public sealed class ConstantGate : Gate
{
    public bool Value { get; }

    public override string GateType => Value ? "CONST1" : "CONST0";

    public ConstantGate(bool value) : base(0)
    {
        Value = value;
        Output = value;
    }

    public override void Evaluate() => Output = Value;
}
