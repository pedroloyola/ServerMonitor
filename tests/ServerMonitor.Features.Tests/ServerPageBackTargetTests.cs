namespace ServerMonitor.Features.Tests;

/// <summary>
/// A server page's inner way back (<see cref="ServerPageBackTarget"/>): set and cleared by the page's view, read by the
/// shell. Fail-safe: a blank label, no action or an action that throws leaves the shell's usual way back.
/// </summary>
public sealed class ServerPageBackTargetTests
{
    [Fact]
    public void ANewTarget_IsNotSet_AndInvokesNothing()
    {
        var target = new ServerPageBackTarget();

        Assert.False(target.IsSet);
        Assert.Null(target.Label);
        Assert.False(target.TryInvoke(out var failure));
        Assert.Null(failure);
    }

    [Fact]
    public void Set_ShowsTheLabel_AndInvokeRunsThePagesAction()
    {
        var target = new ServerPageBackTarget();
        var ran = 0;

        target.Set("List", () => ran++);

        Assert.True(target.IsSet);
        Assert.Equal("List", target.Label);
        Assert.True(target.TryInvoke(out var failure));
        Assert.Null(failure);
        Assert.Equal(1, ran);
    }

    [Fact]
    public void Clear_GivesTheWayBackBack_AndInvokesNothing()
    {
        var target = new ServerPageBackTarget();
        var ran = 0;
        target.Set("List", () => ran++);

        target.Clear();

        Assert.False(target.IsSet);
        Assert.Null(target.Label);
        Assert.False(target.TryInvoke(out _));
        Assert.Equal(0, ran);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ABlankLabel_ClearsTheTarget(string? label)
    {
        var target = new ServerPageBackTarget();
        target.Set("List", () => { });

        target.Set(label, () => { });

        Assert.False(target.IsSet);
        Assert.Null(target.Label);
        Assert.False(target.TryInvoke(out _));
    }

    [Fact]
    public void NoAction_ClearsTheTarget()
    {
        var target = new ServerPageBackTarget();
        target.Set("List", () => { });

        target.Set("List", null);

        Assert.False(target.IsSet);
        Assert.False(target.TryInvoke(out _));
    }

    [Fact]
    public void AnActionThatThrows_ClearsTheTarget_AndReportsTheFailure()
    {
        var target = new ServerPageBackTarget();
        var changed = 0;
        target.Set("List", () => throw new InvalidOperationException("boom"));
        target.Changed += (_, _) => changed++;

        Assert.False(target.TryInvoke(out var failure));

        Assert.IsType<InvalidOperationException>(failure);
        Assert.False(target.IsSet);
        Assert.Null(target.Label);
        Assert.Equal(1, changed);
    }

    [Fact]
    public void Changed_IsRaisedOnlyWhenWhatTheShellShowsChanges()
    {
        var target = new ServerPageBackTarget();
        var changed = 0;
        target.Changed += (_, _) => changed++;

        target.Clear();                 // nothing set: no change
        Assert.Equal(0, changed);

        target.Set("List", () => { });  // set
        Assert.Equal(1, changed);

        target.Set("List", () => { });  // same label: no change
        Assert.Equal(1, changed);

        target.Set("Other", () => { }); // new label
        Assert.Equal(2, changed);

        target.Clear();                 // cleared
        Assert.Equal(3, changed);

        target.Set("", () => { });      // blank on a cleared target: no change
        Assert.Equal(3, changed);
    }

    [Fact]
    public void SettingTheSameLabelAgain_RunsTheNewAction()
    {
        var target = new ServerPageBackTarget();
        var first = 0;
        var second = 0;
        target.Set("List", () => first++);

        target.Set("List", () => second++);
        target.TryInvoke(out _);

        Assert.Equal(0, first);
        Assert.Equal(1, second);
    }

    [Fact]
    public void AnActionThatClearsTheTarget_IsASuccess()
    {
        var target = new ServerPageBackTarget();
        target.Set("List", target.Clear);

        Assert.True(target.TryInvoke(out var failure));

        Assert.Null(failure);
        Assert.False(target.IsSet);
    }

    [Fact]
    public void RequestHeadingFocus_RaisesTheRequest_WithoutChangingTheTarget()
    {
        var target = new ServerPageBackTarget();
        target.Set("List", () => { });
        var requested = 0;
        var changed = 0;
        target.HeadingFocusRequested += (_, _) => requested++;
        target.Changed += (_, _) => changed++;

        target.RequestHeadingFocus();

        Assert.Equal(1, requested);
        Assert.Equal(0, changed);
        Assert.Equal("List", target.Label);
    }

    [Fact]
    public void RequestHeadingFocus_WithNoListener_DoesNothing()
    {
        var target = new ServerPageBackTarget();

        target.RequestHeadingFocus();

        Assert.False(target.IsSet);
    }

    [Fact]
    public void AViewOffersItsTarget_ThroughTheOwnerInterface()
    {
        var view = new View();

        IServerPageBackTargetOwner owner = view;

        Assert.Same(view.BackTarget, owner.BackTarget);
    }

    private sealed class View : IServerPageBackTargetOwner
    {
        public ServerPageBackTarget BackTarget { get; } = new();
    }
}
