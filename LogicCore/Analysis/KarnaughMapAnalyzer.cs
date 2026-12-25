using LogicCore.Connections;
using LogicCore.Gates;
using LogicCore.Interfaces;
using LogicCore.Management;

namespace LogicCore.Analysis;

/// <summary>
/// Builds Karnaugh maps and compares minimum SOP, factored SOP/parity, and
/// minimum POS circuit candidates using the simulator's actual gate objects.
/// </summary>
public sealed class KarnaughMapAnalyzer
{
    private enum SynthesisStrategy
    {
        MinimumSop,
        FactoredSop,
        MinimumPos
    }

    public IReadOnlyList<KarnaughMapResult> AnalyzeAllOutputs(CircuitManager manager)
    {
        ArgumentNullException.ThrowIfNull(manager);

        var switches = manager.Gates.OfType<Switch>()
            .OrderBy(gate => gate.Id, StringComparer.Ordinal)
            .ToArray();
        var lamps = manager.Gates.OfType<Lamp>()
            .OrderBy(gate => gate.Id, StringComparer.Ordinal)
            .ToArray();

        if (switches.Length is < 1 or > 4)
            throw new InvalidOperationException("Karnaugh maps support circuits with 1 to 4 switches.");
        if (lamps.Length == 0)
            throw new InvalidOperationException("Add at least one lamp before generating a Karnaugh map.");

        var truthTable = new TruthTableGenerator();
        var rows = truthTable.Generate(manager);
        var variableNames = switches.Select((gate, index) => GetVariableLabel(gate, index)).ToArray();

        return lamps.Select((lamp, index) => BuildMap(
            lamp.Id,
            GetOutputLabel(lamp, index),
            variableNames,
            rows,
            index)).ToArray();
    }

    public KarnaughMapResult AnalyzeOutput(CircuitManager manager, string outputId)
    {
        if (string.IsNullOrWhiteSpace(outputId))
            throw new ArgumentException("Choose an output lamp.", nameof(outputId));

        return AnalyzeAllOutputs(manager).FirstOrDefault(
                   result => string.Equals(result.OutputId, outputId, StringComparison.Ordinal))
               ?? throw new InvalidOperationException($"Output '{outputId}' was not found.");
    }

    public CircuitSimplificationResult CreateSimplifiedCircuit(CircuitManager source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var maps = AnalyzeAllOutputs(source);
        var strategies = new[]
        {
            SynthesisStrategy.FactoredSop,
            SynthesisStrategy.MinimumSop,
            SynthesisStrategy.MinimumPos
        };
        var candidates = new List<CircuitSimplificationResult>();

        void AddCandidate(IReadOnlyList<SynthesisStrategy> outputStrategies)
        {
            var candidate = BuildCandidate(source, maps, outputStrategies);
            EnsureEquivalentForAllInputs(source, candidate.Circuit);
            candidates.Add(candidate);
        }

        if (maps.Count <= 6)
        {
            var selectedStrategies = new SynthesisStrategy[maps.Count];

            void SearchCombinations(int outputIndex)
            {
                if (outputIndex == selectedStrategies.Length)
                {
                    AddCandidate(selectedStrategies);
                    return;
                }

                foreach (var strategy in strategies)
                {
                    selectedStrategies[outputIndex] = strategy;
                    SearchCombinations(outputIndex + 1);
                }
            }

            SearchCombinations(0);
        }
        else
        {
            foreach (var initialStrategy in strategies)
            {
                var selectedStrategies = Enumerable.Repeat(initialStrategy, maps.Count).ToArray();
                var current = BuildCandidate(source, maps, selectedStrategies);
                EnsureEquivalentForAllInputs(source, current.Circuit);
                candidates.Add(current);

                while (true)
                {
                    CircuitSimplificationResult? bestNeighbor = null;
                    SynthesisStrategy[]? bestNeighborStrategies = null;

                    for (int outputIndex = 0; outputIndex < selectedStrategies.Length; outputIndex++)
                    {
                        foreach (var strategy in strategies)
                        {
                            if (strategy == selectedStrategies[outputIndex])
                                continue;

                            var trialStrategies = (SynthesisStrategy[])selectedStrategies.Clone();
                            trialStrategies[outputIndex] = strategy;
                            var candidate = BuildCandidate(source, maps, trialStrategies);
                            EnsureEquivalentForAllInputs(source, candidate.Circuit);
                            candidates.Add(candidate);

                            if (candidate.SimplifiedGateCount < current.SimplifiedGateCount &&
                                (bestNeighbor is null || candidate.SimplifiedGateCount < bestNeighbor.SimplifiedGateCount))
                            {
                                bestNeighbor = candidate;
                                bestNeighborStrategies = trialStrategies;
                            }
                        }
                    }

                    if (bestNeighbor is null || bestNeighborStrategies is null)
                        break;

                    current = bestNeighbor;
                    selectedStrategies = bestNeighborStrategies;
                }
            }
        }

        var best = candidates
            .OrderBy(candidate => candidate.SimplifiedGateCount)
            .ThenBy(candidate => candidate.StrategyRank)
            .First();

        int originalGateCount = CountLogicGates(source);
        if (best.SimplifiedGateCount >= originalGateCount)
        {
            return new CircuitSimplificationResult(
                originalGateCount,
                source,
                maps,
                $"Original retained; best generated candidate uses {best.SimplifiedGateCount} logic components",
                int.MaxValue);
        }

        return best;
    }

    private CircuitSimplificationResult BuildCandidate(
        CircuitManager source,
        IReadOnlyList<KarnaughMapResult> maps,
        IReadOnlyList<SynthesisStrategy> strategies)
    {
        if (strategies.Count != maps.Count)
            throw new ArgumentException("Each output needs one synthesis strategy.", nameof(strategies));

        var inputs = source.Gates.OfType<Switch>()
            .OrderBy(gate => gate.Id, StringComparer.Ordinal)
            .ToArray();
        var outputs = source.Gates.OfType<Lamp>()
            .OrderBy(gate => gate.Id, StringComparer.Ordinal)
            .ToArray();

        var simplified = new CircuitManager();
        var switches = new Switch[inputs.Length];
        for (int i = 0; i < inputs.Length; i++)
        {
            switches[i] = new Switch
            {
                Id = inputs[i].Id,
                State = inputs[i].State,
                X = 70,
                Y = 80 + i * 110
            };
            simplified.Gates.Add(switches[i]);
        }

        var gateCache = new Dictionary<(string GateType, string FirstInputId, string SecondInputId), IGate>();
        var usedIds = source.Gates.Select(gate => gate.Id).ToHashSet(StringComparer.Ordinal);
        int generatedGateNumber = 0;
        int[] gatePosition = { 0 };

        IGate AddGate(LogicCore.Core.Gate gate)
        {
            string id;
            do
            {
                generatedGateNumber++;
                id = $"simplified_gate_{generatedGateNumber}";
            }
            while (!usedIds.Add(id));

            int position = gatePosition[0]++;
            gate.Id = id;
            gate.X = 260 + (position % 4) * 155;
            gate.Y = 75 + (position / 4) * 110;
            simplified.Gates.Add(gate);
            return gate;
        }

        void AddWire(IGate sourceGate, IGate targetGate, int targetInput)
        {
            simplified.Wires.Add(new Wire(sourceGate, targetGate, targetInput));
        }

        IGate GetUnaryGate(string gateType, IGate input, Func<LogicCore.Core.Gate> create)
        {
            var key = (gateType, input.Id, string.Empty);
            if (gateCache.TryGetValue(key, out var cached))
                return cached;

            var gate = AddGate(create());
            AddWire(input, gate, 0);
            gateCache.Add(key, gate);
            return gate;
        }

        IGate GetBinaryGate(string gateType, IGate first, IGate second, Func<LogicCore.Core.Gate> create)
        {
            if (StringComparer.Ordinal.Compare(first.Id, second.Id) > 0)
            {
                (first, second) = (second, first);
            }

            var key = (gateType, first.Id, second.Id);
            if (gateCache.TryGetValue(key, out var cached))
                return cached;

            var gate = AddGate(create());
            AddWire(first, gate, 0);
            AddWire(second, gate, 1);
            gateCache.Add(key, gate);
            return gate;
        }

        IGate GetConstantGate(bool value)
        {
            var key = (value ? "CONST1" : "CONST0", string.Empty, string.Empty);
            if (gateCache.TryGetValue(key, out var cached))
                return cached;

            var gate = AddGate(new ConstantGate(value));
            gateCache.Add(key, gate);
            return gate;
        }

        IGate GetLiteralSource(int variableIndex, bool isNegated)
        {
            if (!isNegated)
                return switches[variableIndex];
            return GetUnaryGate("NOT", switches[variableIndex], () => new NotGate());
        }

        IGate CreateProductTerm(KarnaughMapGroup group)
        {
            if (group.Pattern.All(value => value < 0))
                return GetConstantGate(true);

            var literals = Enumerable.Range(0, group.Pattern.Length)
                .Where(index => group.Pattern[index] >= 0)
                .Select(index => GetLiteralSource(index, group.Pattern[index] == 0))
                .ToArray();

            IGate current = literals[0];
            for (int i = 1; i < literals.Length; i++)
                current = GetBinaryGate("AND", current, literals[i], () => new AndGate());
            return current;
        }

        IGate CreateFactoredOrTerm(
            int[] commonPattern,
            int firstVariable,
            int firstValue,
            int secondVariable,
            int secondValue)
        {
            IGate current = GetBinaryGate(
                "OR",
                GetLiteralSource(firstVariable, firstValue == 0),
                GetLiteralSource(secondVariable, secondValue == 0),
                () => new ORGate());
            for (int variable = 0; variable < commonPattern.Length; variable++)
            {
                if (commonPattern[variable] < 0)
                    continue;

                current = GetBinaryGate(
                    "AND", current,
                    GetLiteralSource(variable, commonPattern[variable] == 0),
                    () => new AndGate());
            }
            return current;
        }

        IGate CreateFactoredXorTerm(
            int[] commonPattern,
            int firstVariable,
            int secondVariable,
            bool negateXor)
        {
            IGate current = GetBinaryGate(
                negateXor ? "XNOR" : "XOR",
                switches[firstVariable],
                switches[secondVariable],
                () => negateXor ? new XNORGate() : new XORGate());

            for (int variable = 0; variable < commonPattern.Length; variable++)
            {
                if (commonPattern[variable] < 0)
                    continue;

                current = GetBinaryGate(
                    "AND", current,
                    GetLiteralSource(variable, commonPattern[variable] == 0),
                    () => new AndGate());
            }
            return current;
        }

        List<IGate> CreateFactoredTerms(IReadOnlyList<KarnaughMapGroup> groups)
        {
            var terms = new List<IGate>();
            var consumed = new bool[groups.Count];

            for (int first = 0; first < groups.Count; first++)
            {
                if (consumed[first])
                    continue;

                bool factored = false;
                for (int second = first + 1; second < groups.Count; second++)
                {
                    if (consumed[second])
                        continue;

                    if (TryMatchXorPair(groups[first].Pattern, groups[second].Pattern,
                            out int xorFirst, out int xorSecond, out bool negateXor, out int[] xorCommon))
                    {
                        terms.Add(CreateFactoredXorTerm(xorCommon, xorFirst, xorSecond, negateXor));
                        consumed[first] = true;
                        consumed[second] = true;
                        factored = true;
                        break;
                    }

                    if (TryMatchOrPair(groups[first].Pattern, groups[second].Pattern,
                            out int orFirst, out int orFirstValue, out int orSecond, out int orSecondValue, out int[] orCommon))
                    {
                        terms.Add(CreateFactoredOrTerm(orCommon, orFirst, orFirstValue, orSecond, orSecondValue));
                        consumed[first] = true;
                        consumed[second] = true;
                        factored = true;
                        break;
                    }
                }

                if (!factored)
                {
                    terms.Add(CreateProductTerm(groups[first]));
                    consumed[first] = true;
                }
            }

            return terms;
        }

        IGate CreateParitySource(int variableMask, bool negateOutput)
        {
            var selectedInputs = Enumerable.Range(0, switches.Length)
                .Where(index => (variableMask & (1 << (switches.Length - index - 1))) != 0)
                .Select(index => switches[index])
                .ToArray();

            if (selectedInputs.Length == 2 && negateOutput)
                return GetBinaryGate("XNOR", selectedInputs[0], selectedInputs[1], () => new XNORGate());

            IGate current = selectedInputs[0];
            for (int index = 1; index < selectedInputs.Length; index++)
                current = GetBinaryGate("XOR", current, selectedInputs[index], () => new XORGate());

            if (negateOutput)
                current = GetUnaryGate("NOT", current, () => new NotGate());

            return current;
        }

        IGate CreateAtLeastTwoOfFourSource()
        {
            // At least two ones: ab + cd + (a + b)(c + d).
            var ab = GetBinaryGate("AND", switches[0], switches[1], () => new AndGate());
            var cd = GetBinaryGate("AND", switches[2], switches[3], () => new AndGate());
            var aOrB = GetBinaryGate("OR", switches[0], switches[1], () => new ORGate());
            var cOrD = GetBinaryGate("OR", switches[2], switches[3], () => new ORGate());
            var bothPairsNonzero = GetBinaryGate("AND", aOrB, cOrD, () => new AndGate());
            var eitherPairHasTwo = GetBinaryGate("OR", ab, cd, () => new ORGate());
            return GetBinaryGate("OR", eitherPairHasTwo, bothPairsNonzero, () => new ORGate());
        }

        IGate CreateMaxterm(KarnaughMapGroup group)
        {
            var literals = Enumerable.Range(0, group.Pattern.Length)
                .Where(index => group.Pattern[index] >= 0)
                .Select(index => GetLiteralSource(index, group.Pattern[index] == 1))
                .ToArray();

            IGate current = literals[0];
            for (int index = 1; index < literals.Length; index++)
                current = GetBinaryGate("OR", current, literals[index], () => new ORGate());
            return current;
        }

        IGate CreatePosSource(KarnaughMapResult map)
        {
            var zeroValues = new bool[1 << map.VariableNames.Length];
            foreach (var cell in map.Cells.SelectMany(row => row))
                zeroValues[cell.Minterm] = !cell.Value;

            if (!zeroValues.Any(value => value))
                return GetConstantGate(true);
            if (zeroValues.All(value => value))
                return GetConstantGate(false);

            var clauses = FindMinimumGroups(zeroValues, map.VariableNames)
                .Select(CreateMaxterm)
                .ToArray();
            IGate current = clauses[0];
            for (int index = 1; index < clauses.Length; index++)
                current = GetBinaryGate("AND", current, clauses[index], () => new AndGate());
            return current;
        }

        for (int outputIndex = 0; outputIndex < outputs.Length; outputIndex++)
        {
            var map = maps[outputIndex];
            var strategy = strategies[outputIndex];
            IGate outputSource;

            if (strategy == SynthesisStrategy.MinimumPos)
            {
                outputSource = CreatePosSource(map);
            }
            else if (map.Groups.Count == 0)
            {
                outputSource = GetConstantGate(false);
            }
            else if (map.Groups.Count == 1 && map.Groups[0].Pattern.All(value => value < 0))
            {
                outputSource = GetConstantGate(true);
            }
            else if (strategy == SynthesisStrategy.FactoredSop &&
                     TryGetNandNorPattern(map, out bool isNand, out int firstVariable, out int secondVariable))
            {
                outputSource = isNand
                    ? GetBinaryGate("NAND", switches[firstVariable], switches[secondVariable], () => new NANDGate())
                    : GetBinaryGate("NOR", switches[firstVariable], switches[secondVariable], () => new NOR());
            }
            else if (strategy == SynthesisStrategy.FactoredSop &&
                     TryGetParityPattern(map, out int parityMask, out bool negateParity))
            {
                outputSource = CreateParitySource(parityMask, negateParity);
            }
            else if (strategy == SynthesisStrategy.FactoredSop && TryGetAtLeastTwoOfFour(map))
            {
                outputSource = CreateAtLeastTwoOfFourSource();
            }
            else
            {
                var terms = strategy == SynthesisStrategy.FactoredSop
                    ? CreateFactoredTerms(map.Groups)
                    : map.Groups.Select(CreateProductTerm).ToList();
                outputSource = terms[0];
                for (int termIndex = 1; termIndex < terms.Count; termIndex++)
                    outputSource = GetBinaryGate("OR", outputSource, terms[termIndex], () => new ORGate());
            }

            var lamp = new Lamp
            {
                Id = outputs[outputIndex].Id,
                X = 940,
                Y = 80 + outputIndex * 150
            };
            simplified.Gates.Add(lamp);
            AddWire(outputSource, lamp, 0);
        }

        var validation = simplified.TrySimulate();
        if (!validation.IsValid)
            throw new InvalidOperationException(validation.Message);

        return new CircuitSimplificationResult(
            CountLogicGates(source),
            simplified,
            maps,
            GetStrategyLabel(strategies),
            strategies.Sum(StrategyRank));
    }

    private static int CountLogicGates(CircuitManager manager) =>
        manager.Gates.Count(gate => gate is not Switch && gate is not Lamp);

    private static string StrategyLabel(SynthesisStrategy strategy) => strategy switch
    {
        SynthesisStrategy.FactoredSop => "Factored SOP / primitive-gate / parity candidates",
        SynthesisStrategy.MinimumSop => "Minimum SOP",
        SynthesisStrategy.MinimumPos => "Minimum POS",
        _ => "Karnaugh simplification"
    };

    private static string GetStrategyLabel(IReadOnlyList<SynthesisStrategy> strategies)
    {
        var distinctStrategies = strategies.Distinct().ToArray();
        return distinctStrategies.Length == 1
            ? StrategyLabel(distinctStrategies[0])
            : "Mixed: " + string.Join(" + ", distinctStrategies.Select(StrategyLabel));
    }

    private static int StrategyRank(SynthesisStrategy strategy) => strategy switch
    {
        SynthesisStrategy.FactoredSop => 0,
        SynthesisStrategy.MinimumSop => 1,
        SynthesisStrategy.MinimumPos => 2,
        _ => int.MaxValue
    };

    private static void EnsureEquivalentForAllInputs(CircuitManager original, CircuitManager simplified)
    {
        var generator = new TruthTableGenerator();
        var expectedRows = generator.Generate(original);
        var actualRows = generator.Generate(simplified);
        if (expectedRows.Count != actualRows.Count)
            throw new InvalidOperationException("The simplified circuit has a different number of input combinations.");

        for (int rowIndex = 0; rowIndex < expectedRows.Count; rowIndex++)
        {
            if (!expectedRows[rowIndex].InputValues.SequenceEqual(actualRows[rowIndex].InputValues) ||
                !expectedRows[rowIndex].OutputValues.SequenceEqual(actualRows[rowIndex].OutputValues))
            {
                string input = string.Concat(expectedRows[rowIndex].InputValues.Select(value => value ? '1' : '0'));
                throw new InvalidOperationException(
                    $"The generated circuit is not equivalent to the original for input combination {input}.");
            }
        }
    }

    private static bool TryGetParityPattern(KarnaughMapResult map, out int variableMask, out bool negateOutput)
    {
        variableMask = 0;
        negateOutput = false;
        int variableCount = map.VariableNames.Length;
        var values = new bool[1 << variableCount];
        foreach (var cell in map.Cells.SelectMany(row => row))
            values[cell.Minterm] = cell.Value;

        for (int mask = 1; mask < values.Length; mask++)
        {
            bool isOddParity = true;
            bool isEvenParity = true;
            for (int minterm = 0; minterm < values.Length; minterm++)
            {
                bool parity = CountSetBits(minterm & mask) % 2 == 1;
                if (values[minterm] != parity)
                    isOddParity = false;
                if (values[minterm] == parity)
                    isEvenParity = false;
                if (!isOddParity && !isEvenParity)
                    break;
            }

            if (isOddParity || isEvenParity)
            {
                variableMask = mask;
                negateOutput = isEvenParity;
                return true;
            }
        }

        return false;
    }

    private static bool TryGetNandNorPattern(
        KarnaughMapResult map,
        out bool isNand,
        out int firstVariable,
        out int secondVariable)
    {
        isNand = false;
        firstVariable = -1;
        secondVariable = -1;
        int variableCount = map.VariableNames.Length;
        var values = new bool[1 << variableCount];
        foreach (var cell in map.Cells.SelectMany(row => row))
            values[cell.Minterm] = cell.Value;

        for (int first = 0; first < variableCount; first++)
        {
            for (int second = first + 1; second < variableCount; second++)
            {
                bool matchesNand = true;
                bool matchesNor = true;
                for (int minterm = 0; minterm < values.Length; minterm++)
                {
                    bool firstValue = (minterm & (1 << (variableCount - first - 1))) != 0;
                    bool secondValue = (minterm & (1 << (variableCount - second - 1))) != 0;
                    if (values[minterm] != !(firstValue && secondValue))
                        matchesNand = false;
                    if (values[minterm] != !(firstValue || secondValue))
                        matchesNor = false;
                    if (!matchesNand && !matchesNor)
                        break;
                }

                if (matchesNand || matchesNor)
                {
                    isNand = matchesNand;
                    firstVariable = first;
                    secondVariable = second;
                    return true;
                }
            }
        }

        return false;
    }

    private static bool TryGetAtLeastTwoOfFour(KarnaughMapResult map)
    {
        if (map.VariableNames.Length != 4)
            return false;

        var values = new bool[16];
        foreach (var cell in map.Cells.SelectMany(row => row))
            values[cell.Minterm] = cell.Value;

        for (int minterm = 0; minterm < values.Length; minterm++)
        {
            if (values[minterm] != (CountSetBits(minterm) >= 2))
                return false;
        }

        return true;
    }

    private static int CountSetBits(int value)
    {
        int count = 0;
        while (value != 0)
        {
            count += value & 1;
            value >>= 1;
        }
        return count;
    }

    private static bool TryMatchXorPair(
        int[] first,
        int[] second,
        out int firstVariable,
        out int secondVariable,
        out bool negateXor,
        out int[] commonPattern)
    {
        firstVariable = -1;
        secondVariable = -1;
        negateXor = false;
        commonPattern = Array.Empty<int>();
        if (first.Length != second.Length)
            return false;

        var differences = Enumerable.Range(0, first.Length)
            .Where(index => first[index] != second[index]).ToArray();
        if (differences.Length != 2)
            return false;

        firstVariable = differences[0];
        secondVariable = differences[1];
        int firstA = first[firstVariable];
        int firstB = first[secondVariable];
        int secondA = second[firstVariable];
        int secondB = second[secondVariable];

        bool isXor = (firstA == 0 && firstB == 1 && secondA == 1 && secondB == 0) ||
                     (firstA == 1 && firstB == 0 && secondA == 0 && secondB == 1);
        bool isXnor = (firstA == 0 && firstB == 0 && secondA == 1 && secondB == 1) ||
                      (firstA == 1 && firstB == 1 && secondA == 0 && secondB == 0);
        if (!isXor && !isXnor)
            return false;

        negateXor = isXnor;
        commonPattern = CreateCommonPattern(first, second, differences);
        return true;
    }

    private static bool TryMatchOrPair(
        int[] first,
        int[] second,
        out int firstVariable,
        out int firstValue,
        out int secondVariable,
        out int secondValue,
        out int[] commonPattern)
    {
        firstVariable = -1;
        firstValue = -1;
        secondVariable = -1;
        secondValue = -1;
        commonPattern = Array.Empty<int>();
        if (first.Length != second.Length)
            return false;

        var differences = Enumerable.Range(0, first.Length)
            .Where(index => first[index] != second[index]).ToArray();
        if (differences.Length != 2)
            return false;

        int firstDifference = differences[0];
        int secondDifference = differences[1];
        if (first[firstDifference] >= 0 && second[firstDifference] < 0 &&
            first[secondDifference] < 0 && second[secondDifference] >= 0)
        {
            firstVariable = firstDifference;
            firstValue = first[firstDifference];
            secondVariable = secondDifference;
            secondValue = second[secondDifference];
        }
        else if (second[firstDifference] >= 0 && first[firstDifference] < 0 &&
                 second[secondDifference] < 0 && first[secondDifference] >= 0)
        {
            firstVariable = secondDifference;
            firstValue = first[secondDifference];
            secondVariable = firstDifference;
            secondValue = second[firstDifference];
        }
        else
        {
            return false;
        }

        commonPattern = CreateCommonPattern(first, second, differences);
        return true;
    }

    private static int[] CreateCommonPattern(int[] first, int[] second, int[] differingVariables)
    {
        var common = new int[first.Length];
        Array.Fill(common, -1);
        var differingSet = differingVariables.ToHashSet();
        for (int variable = 0; variable < first.Length; variable++)
        {
            if (!differingSet.Contains(variable) && first[variable] == second[variable])
                common[variable] = first[variable];
        }
        return common;
    }

    private static KarnaughMapResult BuildMap(
        string outputId,
        string outputLabel,
        string[] variableNames,
        IReadOnlyList<TruthTableRow> rows,
        int outputIndex)
    {
        int inputCount = variableNames.Length;
        int rowVariableCount = inputCount / 2;
        int columnVariableCount = inputCount - rowVariableCount;
        int rowCount = 1 << rowVariableCount;
        int columnCount = 1 << columnVariableCount;
        var rowLabels = Enumerable.Range(0, rowCount)
            .Select(index => ToBinary(GrayCode(index), rowVariableCount)).ToArray();
        var columnLabels = Enumerable.Range(0, columnCount)
            .Select(index => ToBinary(GrayCode(index), columnVariableCount)).ToArray();

        var valuesByMinterm = new bool[1 << inputCount];
        foreach (var row in rows)
        {
            int minterm = 0;
            foreach (bool input in row.InputValues)
                minterm = (minterm << 1) | (input ? 1 : 0);
            valuesByMinterm[minterm] = row.OutputValues[outputIndex];
        }

        var groups = FindMinimumGroups(valuesByMinterm, variableNames);
        var zeroValuesByMinterm = valuesByMinterm.Select(value => !value).ToArray();
        var posGroups = FindMinimumGroups(zeroValuesByMinterm, variableNames)
            .Select(group => new KarnaughMapGroup(
                group.Number,
                group.Pattern,
                group.Minterms,
                ToMaxtermExpression(group.Pattern, variableNames)))
            .ToList();
        var groupIndexesByMinterm = Enumerable.Range(0, valuesByMinterm.Length)
            .Select(_ => new List<int>()).ToArray();
        for (int groupIndex = 0; groupIndex < groups.Count; groupIndex++)
            foreach (int minterm in groups[groupIndex].Minterms)
                groupIndexesByMinterm[minterm].Add(groupIndex + 1);

        var posGroupIndexesByMinterm = Enumerable.Range(0, valuesByMinterm.Length)
            .Select(_ => new List<int>()).ToArray();
        for (int groupIndex = 0; groupIndex < posGroups.Count; groupIndex++)
            foreach (int minterm in posGroups[groupIndex].Minterms)
                posGroupIndexesByMinterm[minterm].Add(groupIndex + 1);

        var cells = new KarnaughMapCell[rowCount][];
        for (int row = 0; row < rowCount; row++)
        {
            cells[row] = new KarnaughMapCell[columnCount];
            for (int column = 0; column < columnCount; column++)
            {
                string bits = rowLabels[row] + columnLabels[column];
                int minterm = bits.Length == 0 ? 0 : Convert.ToInt32(bits, 2);
                cells[row][column] = new KarnaughMapCell(
                    minterm,
                    valuesByMinterm[minterm],
                    groupIndexesByMinterm[minterm].ToArray(),
                    posGroupIndexesByMinterm[minterm].ToArray());
            }
        }

        string expression = groups.Count == 0
            ? "0"
            : groups.Any(group => group.Pattern.All(value => value < 0))
                ? "1"
                : string.Join(" + ", groups.Select(group => group.Expression));

        string posExpression = posGroups.Count == 0
            ? "1"
            : posGroups.Any(group => group.Pattern.All(value => value < 0))
                ? "0"
                : string.Join(" · ", posGroups.Select(group => group.Expression));

        return new KarnaughMapResult(
            outputId,
            outputLabel,
            variableNames,
            rowLabels,
            columnLabels,
            rowVariableCount,
            columnVariableCount,
            cells,
            groups,
            expression,
            posGroups,
            posExpression);
    }

    private static string ToMaxtermExpression(int[] pattern, string[] variableNames)
    {
        var literals = new List<string>();
        for (int index = 0; index < pattern.Length; index++)
        {
            if (pattern[index] == 0)
                literals.Add(variableNames[index]);
            else if (pattern[index] == 1)
                literals.Add("¬" + variableNames[index]);
        }

        return literals.Count == 0 ? "0" : "(" + string.Join(" + ", literals) + ")";
    }

    private static List<KarnaughMapGroup> FindMinimumGroups(bool[] values, string[] variableNames)
    {
        var onMinterms = Enumerable.Range(0, values.Length).Where(index => values[index]).ToArray();
        if (onMinterms.Length == 0)
            return new List<KarnaughMapGroup>();

        int variableCount = variableNames.Length;
        var primes = new List<Cube>();
        int patternCount = (int)Math.Pow(3, variableCount);
        for (int code = 0; code < patternCount; code++)
        {
            int value = code;
            var pattern = new int[variableCount];
            for (int variable = variableCount - 1; variable >= 0; variable--)
            {
                int digit = value % 3;
                value /= 3;
                pattern[variable] = digit switch { 0 => -1, 1 => 0, _ => 1 };
            }

            var covered = GetCoveredMinterms(pattern, values.Length);
            if (covered.Length == 0 || covered.Any(minterm => !values[minterm]))
                continue;

            bool canExpand = false;
            for (int variable = 0; variable < pattern.Length; variable++)
            {
                if (pattern[variable] < 0)
                    continue;
                int previous = pattern[variable];
                pattern[variable] = -1;
                int[] expanded = GetCoveredMinterms(pattern, values.Length);
                pattern[variable] = previous;
                if (expanded.All(minterm => values[minterm]))
                {
                    canExpand = true;
                    break;
                }
            }

            if (!canExpand)
                primes.Add(new Cube((int[])pattern.Clone(), covered));
        }

        uint targetMask = 0;
        foreach (int minterm in onMinterms)
            targetMask |= 1u << minterm;

        List<Cube>? best = null;
        int bestLiteralCount = int.MaxValue;
        var visited = new Dictionary<(uint Covered, int Terms), int>();

        void Search(uint coveredMask, List<Cube> selected, int literalCount)
        {
            if ((coveredMask & targetMask) == targetMask)
            {
                if (best == null || selected.Count < best.Count ||
                    (selected.Count == best.Count && literalCount < bestLiteralCount))
                {
                    best = selected.ToList();
                    bestLiteralCount = literalCount;
                }
                return;
            }

            if (best != null && selected.Count >= best.Count)
                return;

            var state = (coveredMask, selected.Count);
            if (visited.TryGetValue(state, out int knownLiteralCount) && knownLiteralCount <= literalCount)
                return;
            visited[state] = literalCount;

            int nextMinterm = -1;
            List<Cube>? options = null;
            foreach (int minterm in onMinterms)
            {
                if ((coveredMask & (1u << minterm)) != 0)
                    continue;
                var candidates = primes.Where(cube =>
                    cube.Minterms.Contains(minterm) && !selected.Contains(cube)).ToList();
                if (options == null || candidates.Count < options.Count)
                {
                    nextMinterm = minterm;
                    options = candidates;
                }
            }

            if (nextMinterm < 0 || options == null || options.Count == 0)
                return;

            foreach (var cube in options.OrderBy(item => item.LiteralCount).ThenBy(item => item.Key, StringComparer.Ordinal))
            {
                selected.Add(cube);
                Search(coveredMask | cube.CoverageMask, selected, literalCount + cube.LiteralCount);
                selected.RemoveAt(selected.Count - 1);
            }
        }

        Search(0, new List<Cube>(), 0);
        if (best == null)
            throw new InvalidOperationException("The Karnaugh map could not cover every output-one cell.");

        var ordered = best.OrderBy(cube => cube.Key, StringComparer.Ordinal).ToArray();
        return ordered.Select((cube, index) => new KarnaughMapGroup(
            index + 1,
            cube.Pattern,
            cube.Minterms,
            cube.ToExpression(variableNames))).ToList();
    }

    private static int[] GetCoveredMinterms(int[] pattern, int mintermCount)
    {
        var result = new List<int>();
        for (int minterm = 0; minterm < mintermCount; minterm++)
        {
            bool matches = true;
            for (int variable = 0; variable < pattern.Length; variable++)
            {
                if (pattern[variable] < 0)
                    continue;
                int bit = (minterm >> (pattern.Length - variable - 1)) & 1;
                if (bit != pattern[variable])
                {
                    matches = false;
                    break;
                }
            }
            if (matches)
                result.Add(minterm);
        }
        return result.ToArray();
    }

    private static string GetVariableLabel(Switch gate, int index)
    {
        if (gate.Id.StartsWith("input_", StringComparison.Ordinal) && gate.Id.Length > 6)
            return gate.Id[6..];
        return index < 26 ? ((char)('A' + index)).ToString() : $"X{index + 1}";
    }

    private static string GetOutputLabel(Lamp gate, int index)
    {
        if (gate.Id.StartsWith("output_", StringComparison.Ordinal) && gate.Id.Length > 7)
            return gate.Id[7..];
        return $"F{index + 1}";
    }

    private static int GrayCode(int value) => value ^ (value >> 1);

    private static string ToBinary(int value, int width) =>
        width == 0 ? string.Empty : Convert.ToString(value, 2).PadLeft(width, '0');

    private sealed class Cube
    {
        public int[] Pattern { get; }
        public int[] Minterms { get; }
        public uint CoverageMask { get; }
        public int LiteralCount { get; }
        public string Key { get; }

        public Cube(int[] pattern, int[] minterms)
        {
            Pattern = pattern;
            Minterms = minterms;
            LiteralCount = pattern.Count(value => value >= 0);
            Key = string.Join("", pattern.Select(value => value < 0 ? "-" : value.ToString()));
            foreach (int minterm in minterms)
                CoverageMask |= 1u << minterm;
        }

        public string ToExpression(string[] variableNames)
        {
            var literals = new List<string>();
            for (int i = 0; i < Pattern.Length; i++)
            {
                if (Pattern[i] == 0)
                    literals.Add("¬" + variableNames[i]);
                else if (Pattern[i] == 1)
                    literals.Add(variableNames[i]);
            }
            return literals.Count == 0 ? "1" : string.Join(" · ", literals);
        }
    }
}

public sealed class KarnaughMapCell
{
    public int Minterm { get; }
    public bool Value { get; }
    public int[] GroupNumbers { get; }
    public int[] PosGroupNumbers { get; }

    public KarnaughMapCell(int minterm, bool value, int[] groupNumbers)
        : this(minterm, value, groupNumbers, Array.Empty<int>())
    {
    }

    public KarnaughMapCell(int minterm, bool value, int[] groupNumbers, int[] posGroupNumbers)
    {
        Minterm = minterm;
        Value = value;
        GroupNumbers = groupNumbers;
        PosGroupNumbers = posGroupNumbers;
    }
}

public sealed class KarnaughMapGroup
{
    public int Number { get; }
    public int[] Pattern { get; }
    public int[] Minterms { get; }
    public string Expression { get; }

    public KarnaughMapGroup(int number, int[] pattern, int[] minterms, string expression)
    {
        Number = number;
        Pattern = pattern;
        Minterms = minterms;
        Expression = expression;
    }
}

public sealed class KarnaughMapResult
{
    public string OutputId { get; }
    public string OutputLabel { get; }
    public string[] VariableNames { get; }
    public string[] RowLabels { get; }
    public string[] ColumnLabels { get; }
    public int RowVariableCount { get; }
    public int ColumnVariableCount { get; }
    public KarnaughMapCell[][] Cells { get; }
    public IReadOnlyList<KarnaughMapGroup> Groups { get; }
    public string Expression { get; }
    public IReadOnlyList<KarnaughMapGroup> PosGroups { get; }
    public string PosExpression { get; }

    public string RowVariableLabel => string.Concat(VariableNames.Take(RowVariableCount));
    public string ColumnVariableLabel => string.Concat(VariableNames.Skip(RowVariableCount));

    public KarnaughMapResult(
        string outputId,
        string outputLabel,
        string[] variableNames,
        string[] rowLabels,
        string[] columnLabels,
        int rowVariableCount,
        int columnVariableCount,
        KarnaughMapCell[][] cells,
        IReadOnlyList<KarnaughMapGroup> groups,
        string expression,
        IReadOnlyList<KarnaughMapGroup>? posGroups = null,
        string? posExpression = null)
    {
        OutputId = outputId;
        OutputLabel = outputLabel;
        VariableNames = variableNames;
        RowLabels = rowLabels;
        ColumnLabels = columnLabels;
        RowVariableCount = rowVariableCount;
        ColumnVariableCount = columnVariableCount;
        Cells = cells;
        Groups = groups;
        Expression = expression;
        PosGroups = posGroups ?? Array.Empty<KarnaughMapGroup>();
        PosExpression = posExpression ?? expression;
    }
}

public sealed class CircuitSimplificationResult
{
    public int OriginalGateCount { get; }
    public CircuitManager Circuit { get; }
    public IReadOnlyList<KarnaughMapResult> Outputs { get; }
    public string Strategy { get; }
    internal int StrategyRank { get; }

    public int SimplifiedGateCount => Circuit.Gates.Count(gate => gate is not Switch && gate is not Lamp);
    public bool IsImproved => SimplifiedGateCount < OriginalGateCount;

    public CircuitSimplificationResult(
        int originalGateCount,
        CircuitManager circuit,
        IReadOnlyList<KarnaughMapResult> outputs,
        string strategy,
        int strategyRank)
    {
        OriginalGateCount = originalGateCount;
        Circuit = circuit;
        Outputs = outputs;
        Strategy = strategy;
        StrategyRank = strategyRank;
    }
}
