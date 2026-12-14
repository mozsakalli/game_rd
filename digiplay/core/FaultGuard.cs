using System;

namespace Digiplay;

// Motor genelinde hata siniri ve dugum-bazli devre kesici (circuit breaker).
// Bir Node hook'u (OnEnter/OnReady/OnUpdate/OnLateUpdate/OnExit/Encode/OnPointer*)
// patlarsa oyun cokmez; yapisal log duser, tekrarlayan hatada dugum izole edilir.
public static class FaultGuard
{
    public const int DefaultMaxFaults = 3;

    public static int MaxFaultsPerNode = DefaultMaxFaults;
    public static int TotalFaults { get; private set; }
    public static Action<Node, string, Exception> OnFault;

    public static void ResetStats() => TotalFaults = 0;

    public static void RecordFault(Node node, string phase, Exception ex)
    {
        TotalFaults++;
        string path = node != null ? node.GetPath() : "<global>";
        string ctx = path + "::" + phase;
        if (node != null)
        {
            node._faultCount++;
            if (node._faultCount >= MaxFaultsPerNode)
            {
                node._faulted = true;
                Log.Fault("fault", $"{ex.GetType().Name}: {ex.Message} [ISOLATED after {node._faultCount} faults]", ctx);
            }
            else
            {
                Log.Error("fault", $"{ex.GetType().Name}: {ex.Message} ({node._faultCount}/{MaxFaultsPerNode})", ctx);
            }
        }
        else
        {
            Log.Error("fault", $"{ex.GetType().Name}: {ex.Message}", ctx);
        }
        OnFault?.Invoke(node, phase, ex);
    }
}
