namespace ServerMonitor.Connector.Tests;

public sealed class ConnectorBehaviourTests
{
    [Fact]
    public void Run_WritesTheOneFixedLine_AndExitsWithANonZeroCode()
    {
        var error = new StringWriter();

        var exit = Program.Run(error);

        Assert.Equal("ServerAlyzer is not running or the AI connection is off" + Environment.NewLine, error.ToString());
        Assert.NotEqual(0, exit);
        Assert.Equal(Program.ExitUnavailable, exit);
    }

    [Fact]
    public void Run_AnswersEveryCallTheSameWay()
    {
        var first = new StringWriter();
        var second = new StringWriter();

        Assert.Equal(Program.Run(first), Program.Run(second));
        Assert.Equal(first.ToString(), second.ToString());
    }
}
