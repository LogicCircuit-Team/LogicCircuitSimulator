using LogicCore.Gates;
using LogicCore.Management;

namespace LogicCore.Analysis;

public static class ImportedCircuitLayout
{
    public static void Arrange(CircuitManager manager)
    {
        var gates = manager.Gates.Where(g => g is not Switch && g is not Lamp).ToList();
        if (gates.Count <= 64)
            return;

        var validation = LogicCore.Validation.CircuitValidator.TryGetEvaluationOrder(manager, out var order);
        if (!validation.IsValid)
            throw new InvalidOperationException(validation.Message);

        gates = order.Where(g => g is not Switch && g is not Lamp).ToList();
        int columns = Math.Min(12, (int)Math.Ceiling(Math.Sqrt(gates.Count)));
        for (int i = 0; i < gates.Count; i++)
        {
            gates[i].X = 350 + i % columns * 240;
            gates[i].Y = 80 + i / columns * 180;
        }

        double outputX = 350 + (columns - 1) * 240 + 270;
        var outputSources = manager.Wires
            .Where(w => w.TargetGate is Lamp)
            .ToDictionary(w => (Lamp)w.TargetGate, w => w.SourceGate.Y);
        double nextOutputY = 80;
        foreach (var lamp in manager.Gates.OfType<Lamp>()
            .OrderBy(l => outputSources.GetValueOrDefault(l, 80))
            .ThenBy(l => l.Id, StringComparer.Ordinal))
        {
            lamp.X = outputX;
            lamp.Y = Math.Max(nextOutputY, outputSources.GetValueOrDefault(lamp, 80));
            nextOutputY = lamp.Y + 120;
        }
    }

}
