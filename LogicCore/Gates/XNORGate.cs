using LogicCore.Core;
using System.Linq;

namespace LogicCore.Gates;

public sealed class XNORGate : Gate
{
    public override string GateType => "XNOR";

    public XNORGate() : base(2)
    {
    }

    public override void Evaluate() => Output = Inputs.Count(value => value) % 2 == 0;
}
