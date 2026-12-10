// Fleet Battler and its source-linked qualification project consume the same Framework scheduler.
global using DXSharp.Framework.Workloads;

// Retain the existing sample namespace during migration of its explicit using directives.
namespace FleetBattler.Engine {
    internal static class WorkloadNamespaceMarker { }
}
