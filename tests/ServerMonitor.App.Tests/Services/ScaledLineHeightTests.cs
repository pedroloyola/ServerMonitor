using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using ServerMonitor.App.Services;

namespace ServerMonitor.App.Tests.Services;

/// <summary>
/// SVA-21 PR B. The shared typography's rule: line height = token x text scale, exactly the token at 100 %, the scale
/// normalized like the shared source (NaN, an infinity or below 1 is 1), and the texts it updates held weakly.
/// </summary>
public sealed class ScaledLineHeightTests
{
    // Every line height token of the ramp (Styles/Tokens/Typography.xaml), plus the gallery-local 40.
    public static TheoryData<double> Tokens() =>
        [56, 42, 36, 28, 24, 20, 16, 18, 14, 40, 30, 48, 50, 31, 27, 21, 22, 13, 53, 45, 35, 19, 25];

    [Theory]
    [MemberData(nameof(Tokens))]
    public void At100Percent_TheLineHeightIsTheTokenItself(double token)
    {
        Assert.Equal(token, ScaledLineHeight.For(token, 1, scalesWithText: true));
        Assert.Equal(BitConverter.DoubleToInt64Bits(token), BitConverter.DoubleToInt64Bits(ScaledLineHeight.For(token, 1, true)));
    }

    [Theory]
    [InlineData(20, 1.5, 30)]
    [InlineData(20, 2, 40)]
    [InlineData(16, 2.25, 36)]
    [InlineData(21, 1.25, 26.25)]
    public void AboveIt_TheLineHeightGrowsInTheSameProportion(double token, double scale, double expected)
    {
        Assert.Equal(expected, ScaledLineHeight.For(token, scale, scalesWithText: true), 10);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    [InlineData(0.5)]
    [InlineData(0)]
    [InlineData(-2)]
    public void AnUnusableScale_IsOne(double scale)
    {
        Assert.Equal(20, ScaledLineHeight.For(20, scale, scalesWithText: true));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(1.5)]
    [InlineData(2.25)]
    public void ATextThatDoesNotScale_KeepsTheToken(double scale)
    {
        // IsTextScaleFactorEnabled off, or a fixed slot on another screen (SVA-73): exactly as before PR B.
        Assert.Equal(18, ScaledLineHeight.For(18, scale, scalesWithText: false));
    }

    [Theory]
    [InlineData(20, true)]
    [InlineData(0.5, true)]
    [InlineData(0, false)]
    [InlineData(-1, false)]
    [InlineData(double.NaN, false)]
    [InlineData(double.PositiveInfinity, false)]
    public void OnlyAFinitePositiveValue_IsAToken(double value, bool token)
    {
        Assert.Equal(token, ScaledLineHeight.IsToken(value));
    }

    [Fact]
    public void TheTargets_AreEachHeldOnce_AndForgotten()
    {
        var targets = new TextScaleTargets<object>();
        var a = new object();
        var b = new object();

        targets.Track(a);
        targets.Track(a);
        targets.Track(b);
        Assert.Equal(2, targets.Snapshot().Count);
        Assert.Contains(a, targets.Snapshot());

        targets.Forget(a);
        targets.Forget(a);
        Assert.Same(b, Assert.Single(targets.Snapshot()));
        Assert.Throws<ArgumentNullException>(() => targets.Track(null!));
        Assert.Throws<ArgumentNullException>(() => targets.Forget(null!));
    }

    [Fact]
    public void TheSnapshot_IsACopy_SoApplyingCanChangeTheSet()
    {
        var targets = new TextScaleTargets<object>();
        var a = new object();
        targets.Track(a);

        var snapshot = targets.Snapshot();
        targets.Forget(a);
        targets.Track(new object());

        Assert.Same(a, Assert.Single(snapshot));
    }

    [Fact]
    public void ADroppedText_IsCollected_WithoutBeingForgotten()
    {
        var targets = new TextScaleTargets<object>();
        var kept = new object();
        targets.Track(kept);
        var dropped = TrackDropped(targets, 50);

        Collect();

        Assert.All(dropped, reference => Assert.False(reference.TryGetTarget(out _)));
        Assert.Same(kept, Assert.Single(targets.Snapshot()));
        GC.KeepAlive(kept);
    }

    [Fact]
    public void AFinalizedText_IsNotInTheSnapshot_BeforeItIsCollected()
    {
        // The 1.1.26 text size crash: a dropped WinRT text is finalized (its native reference disposed) one collection
        // before it is really collected, and a table that tracks resurrection still lists it in between. Walking it
        // then threw ObjectDisposedException out of the dispatcher callback. One collection with its finalizers, and
        // no second one, leaves the dropped texts exactly in that state.
        var targets = new TextScaleTargets<object>();
        var kept = new object();
        targets.Track(kept);
        var finalized = new FinalizedCount();
        TrackFinalizable(targets, 50, finalized);

        GC.Collect();
        GC.WaitForPendingFinalizers();

        Assert.Equal(50, Volatile.Read(ref finalized.Value));
        Assert.Same(kept, Assert.Single(targets.Snapshot()));
        GC.KeepAlive(kept);
    }

    [Fact]
    public void AWinRTText_WhoseWrapperWasCollected_IsStillInTheSnapshot()
    {
        // The stale line heights after a live text size change: a WinRT text on screen is held by the native tree, not by
        // its managed wrapper, so the wrapper can be collected while the text still shows. A set keyed by the wrapper then
        // never reaches that text again. A real WinRT object stands for it here: only a native reference keeps it alive.
        var targets = new TextScaleTargets<object>();
        var native = TrackWinRTObject(targets, out var wrapperHandle);
        try
        {
            Collect();
            Assert.Null(wrapperHandle.Target); // The wrapper that was tracked is gone, the native object is not.

            var reached = Assert.Single(targets.Snapshot());
            Assert.True(IsWrapperOf(reached, native)); // A new wrapper for the same native object.
            Assert.Same(reached, Assert.Single(targets.Snapshot()));
        }
        finally
        {
            wrapperHandle.Free();
            Marshal.Release(native);
        }
    }

    [Fact]
    public void AWinRTTextTrackedThroughTwoWrappers_IsInTheSnapshotOnce_AndLeavesWhenItDies()
    {
        var targets = new TextScaleTargets<object>();
        var native = TrackWinRTObject(targets, out var wrapperHandle);
        wrapperHandle.Free();
        Collect();
        TrackNewWrapper(targets, native); // Its style set again on a new wrapper: a second entry for the same object.
        Assert.Equal(2, targets.Count);

        Assert.Equal(1, SnapshotCount(targets));
        Assert.Equal(1, targets.Count);

        Marshal.Release(native);
        Collect();
        Assert.Equal(0, SnapshotCount(targets));
        Assert.Equal(0, targets.Count);
    }

    [Fact]
    public void DroppedTexts_DoNotMakeTheSetGrow_BetweenTwoChanges()
    {
        var targets = new TextScaleTargets<object>();
        var kept = new object();
        targets.Track(kept);

        for (var round = 0; round < 100; round++)
        {
            TrackDropped(targets, 100);
            Collect();
        }

        // 10,000 texts tracked and dropped without a single walk: only what the last prune could not know is dead stays.
        Assert.InRange(targets.Count, 1, 300);
        Assert.Same(kept, Assert.Single(targets.Snapshot()));
        Assert.Equal(1, targets.Count);
        GC.KeepAlive(kept);
    }

    // A WinRT object with a native weak reference source, like every XAML element. Returns its IUnknown (one native
    // reference held by the test) and a weak GC handle to the wrapper that was tracked (a GC handle never makes a new
    // wrapper, unlike a weak reference).
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static IntPtr TrackWinRTObject(TextScaleTargets<object> targets, out GCHandle wrapperHandle)
    {
        object wrapper = new Windows.Foundation.Collections.PropertySet();
        var native = Identity(wrapper);
        Assert.Equal(0, Marshal.QueryInterface(native, in IWeakReferenceSource, out var source));
        Marshal.Release(source);
        targets.Track(wrapper);
        wrapperHandle = GCHandle.Alloc(wrapper, GCHandleType.Weak);
        return native;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void TrackNewWrapper(TextScaleTargets<object> targets, IntPtr native) =>
        targets.Track(WinRT.MarshalInspectable<object>.FromAbi(native));

    // The snapshot's wrappers stay in this frame only, so a Debug build keeps none of them alive for the caller.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int SnapshotCount(TextScaleTargets<object> targets) => targets.Snapshot().Count;

    private static readonly Guid IWeakReferenceSource = new("00000038-0000-0000-C000-000000000046");
    private static readonly Guid IUnknown = new("00000000-0000-0000-C000-000000000046");

    // The native identity (IUnknown) of a wrapper; the caller owns the reference it returns.
    private static IntPtr Identity(object wrapper)
    {
        Assert.True(ComWrappers.TryGetComInstance(wrapper, out var unknown));
        try
        {
            Assert.Equal(0, Marshal.QueryInterface(unknown, in IUnknown, out var identity));
            return identity;
        }
        finally
        {
            Marshal.Release(unknown);
        }
    }

    private static bool IsWrapperOf(object wrapper, IntPtr native)
    {
        var identity = Identity(wrapper);
        Marshal.Release(identity);
        return identity == native;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void TrackFinalizable(TextScaleTargets<object> targets, int count, FinalizedCount finalized)
    {
        for (var i = 0; i < count; i++)
        {
            targets.Track(new FinalizableText(finalized));
        }
    }

    private sealed class FinalizedCount
    {
        public int Value;
    }

    // Stands for a WinRT wrapper, whose finalizer releases its native reference.
    private sealed class FinalizableText(FinalizedCount finalized)
    {
        ~FinalizableText() => Interlocked.Increment(ref finalized.Value);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference<object>[] TrackDropped(TextScaleTargets<object> targets, int count)
    {
        var references = new WeakReference<object>[count];
        for (var i = 0; i < count; i++)
        {
            var text = new object();
            targets.Track(text);
            references[i] = new WeakReference<object>(text);
        }

        return references;
    }

    private static void Collect()
    {
        for (var i = 0; i < 3; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
    }
}
