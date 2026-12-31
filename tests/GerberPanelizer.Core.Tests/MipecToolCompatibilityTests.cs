using GerberPanelizer.Core.Geometry;
using GerberPanelizer.Core.Machines.Mipec;
using Xunit;

namespace GerberPanelizer.Core.Tests;

public sealed class MipecToolCompatibilityTests
{
    [Theory]
    [InlineData(MipecOperationKind.Drill, "Drill", true)]
    [InlineData(MipecOperationKind.Drill, "Mill", false)]
    [InlineData(MipecOperationKind.Drill, "Engraver", false)]
    [InlineData(MipecOperationKind.Drill, "Custom", false)]
    [InlineData(MipecOperationKind.Outline, "Drill", false)]
    [InlineData(MipecOperationKind.Outline, "Mill", true)]
    [InlineData(MipecOperationKind.Outline, "Engraver", false)]
    [InlineData(MipecOperationKind.Outline, "Custom", false)]
    [InlineData(MipecOperationKind.CopperTop, "Drill", false)]
    [InlineData(MipecOperationKind.CopperTop, "Mill", true)]
    [InlineData(MipecOperationKind.CopperTop, "Engraver", true)]
    [InlineData(MipecOperationKind.CopperTop, "Custom", false)]
    [InlineData(MipecOperationKind.CopperBottom, "Drill", false)]
    [InlineData(MipecOperationKind.CopperBottom, "Mill", true)]
    [InlineData(MipecOperationKind.CopperBottom, "Engraver", true)]
    [InlineData(MipecOperationKind.CopperBottom, "Custom", false)]
    public void AssignmentAndForgedPlanRespectOperationType(MipecOperationKind kind, string type, bool allowed)
    {
        var tool = new MipecTool(7, "Test", type, .8, 30, 0, "", 3);
        var operation = new MipecPlanOperation(kind, 1, PcbBounds.Empty, .8);
        var geometry = new MipecPanelPlan(1, [operation], 0);
        Assert.Equal(allowed, MipecPanelPlanner.IsToolCompatible(kind, tool));
        var selected = MipecPanelPlanner.AssignTools(geometry, [tool], overrides: new Dictionary<int, int?> { [0] = 7 });
        Assert.Equal(allowed ? MipecToolMatch.Assigned : MipecToolMatch.Incompatible, selected.Operations[0].ToolMatch);
        Assert.Equal(allowed, MipecPanelSimulation.CanBuild(selected));
        var forged = geometry with { Operations = [operation with { Tool = tool, ToolMatch = MipecToolMatch.Assigned }] };
        Assert.Equal(allowed, MipecPanelSimulation.CanBuild(forged));
        if (!allowed) Assert.Throws<InvalidOperationException>(() => MipecPanelSimulation.Build(forged));
    }

    [Fact]
    public void AutomaticDrillingIgnoresMillsOfTheSameDiameter()
    {
        var drill = new MipecTool(1, "Drill", "Drill", .8, 30, 0, "", 1);
        var mill = drill with { Number = 2, Type = "Mill", Slot = 2 };
        var geometry = new MipecPanelPlan(1, [new(MipecOperationKind.Drill, 1, PcbBounds.Empty, .8)], 0);
        var plan = MipecPanelPlanner.AssignTools(geometry, [mill, drill]);
        Assert.Equal(MipecToolMatch.Assigned, plan.Operations[0].ToolMatch);
        Assert.Equal(1, plan.Operations[0].Tool!.Number);
    }
}
