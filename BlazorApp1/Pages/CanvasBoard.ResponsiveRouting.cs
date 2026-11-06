using BlazorApp1.Presentation;
using LogicCore.Interfaces;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace BlazorApp1.Pages;

public partial class CanvasBoard
{
    private CancellationTokenSource? _routingCancellation;

    [Parameter]
    public bool EnableResponsiveRouting { get; set; } = true;

    private async Task PreparePresentationRoutesAsync(CancellationToken cancellationToken)
    {
        if (Manager == null)
            return;
        var key = GetPresentationGeometryKey();
        if (_presentationGeometryHash == key)
            return;

        var geometry = CreatePresentationGeometry();
        var routes = await ResponsiveWireLayout.BuildAsync(geometry.Wires, geometry.Boxes, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (GetPresentationGeometryKey() != key)
        {
            _syncPending = true;
            return;
        }

        _presentationRoutes = routes;
        _presentationGeometryHash = key;
    }

    private int GetPresentationGeometryKey()
    {
        var hash = new HashCode();
        foreach (var gate in Manager.Gates)
        {
            if (gate == null) continue;
            hash.Add(gate);
            hash.Add(gate.X);
            hash.Add(gate.Y);
            hash.Add(gate.Inputs?.Length ?? 0);
        }

        foreach (var wire in Manager.Wires)
        {
            if (wire?.SourceGate == null || wire.TargetGate == null) continue;
            hash.Add(wire);
            hash.Add(wire.SourceGate);
            hash.Add(wire.TargetGate);
            hash.Add(wire.TargetInputIndex);
        }

        return hash.ToHashCode();
    }

    private (WireEndpoints[] Wires, BoardBox[] Boxes) CreatePresentationGeometry()
    {
        var validGates = Manager.Gates.Where(g => g != null).ToArray();
        var gateSet = new HashSet<IGate>(validGates, ReferenceEqualityComparer.Instance);

        var boxes = validGates
            .Select(g => new BoardBox(g.X - 8, g.Y - 8, g.X + GateWidth + 8, g.Y + GateHeight + 8))
            .ToArray();

        var wires = Manager.Wires
            .Where(w => w != null && w.SourceGate != null && w.TargetGate != null &&
                gateSet.Contains(w.SourceGate) && gateSet.Contains(w.TargetGate) &&
                w.TargetGate.Inputs != null &&
                w.TargetInputIndex >= 0 && w.TargetInputIndex < w.TargetGate.Inputs.Length)
            .Select(w =>
            {
                var start = GetOutputPinPosition(w.SourceGate);
                var end = GetInputPinPosition(w.TargetGate, w.TargetInputIndex);
                return new WireEndpoints(w, new BoardPoint(start.X, start.Y), new BoardPoint(end.X, end.Y));
            })
            .ToArray();

        return (wires, boxes);
    }

    private async Task RequestResponsiveDrawAsync()
    {
        if (Manager == null)
            return;

        if (!await EnsureEngineInitializedAsync() || _engineModule == null)
        {
            _redrawAfterRender = true;
            return;
        }

        if (_isSyncing)
        {
            _syncPending = true;
            _routingCancellation?.Cancel();
            return;
        }

        _isSyncing = true;
        try
        {
            do
            {
                _syncPending = false;
                var cancellation = new CancellationTokenSource();
                _routingCancellation = cancellation;
                try
                {
                    await PreparePresentationRoutesAsync(cancellation.Token);
                    if (!_engineInitialized || _engineModule == null)
                        break;
                    if (_syncPending)
                        continue;
                    var payload = BuildScenePayload();
                    await _engineModule.InvokeVoidAsync("syncScene", _viewportId, payload);
                }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
                {
                    _syncPending = _engineInitialized;
                }
                finally
                {
                    if (ReferenceEquals(_routingCancellation, cancellation))
                        _routingCancellation = null;
                    cancellation.Dispose();
                }
            }
            while (_syncPending && _engineInitialized);
        }
        finally
        {
            _isSyncing = false;
        }
    }

}
