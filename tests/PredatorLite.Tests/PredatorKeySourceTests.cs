using System.Runtime.InteropServices;
using PredatorLite.Core.Abstractions;
using PredatorLite.Platform.Windows.SystemIntegration;

namespace PredatorLite.Tests;

public sealed class PredatorKeySourceTests
{
    [Fact]
    public void UnrelatedScanCodeIsPassedThrough()
    {
        PredatorKeyState state = new();

        PredatorKeyDecision decision = state.Handle(
            PredatorKeyState.KeyDownMessage,
            virtualKey: 0,
            scanCode: 0x74,
            flags: 0);

        Assert.False(decision.ShouldSuppress);
        Assert.False(decision.ShouldActivate);
    }

    [Fact]
    public void InitialKeyDownIsSuppressedWithoutActivation()
    {
        PredatorKeyState state = new();

        PredatorKeyDecision decision = Press(state);

        Assert.True(decision.ShouldSuppress);
        Assert.False(decision.ShouldActivate);
    }

    [Fact]
    public void RepeatedKeyDownDoesNotActivate()
    {
        PredatorKeyState state = new();
        Press(state);

        PredatorKeyDecision decision = Press(state);

        Assert.True(decision.ShouldSuppress);
        Assert.False(decision.ShouldActivate);
    }

    [Fact]
    public void KeyUpActivatesOnlyOnceAfterKeyDown()
    {
        PredatorKeyState state = new();
        Press(state);

        PredatorKeyDecision firstRelease = Release(state);
        PredatorKeyDecision secondRelease = Release(state);

        Assert.True(firstRelease.ShouldSuppress);
        Assert.True(firstRelease.ShouldActivate);
        Assert.True(secondRelease.ShouldSuppress);
        Assert.False(secondRelease.ShouldActivate);
    }

    [Fact]
    public void IsolatedKeyUpIsSuppressedWithoutActivation()
    {
        PredatorKeyState state = new();

        PredatorKeyDecision decision = Release(state);

        Assert.True(decision.ShouldSuppress);
        Assert.False(decision.ShouldActivate);
    }

    [Fact]
    public void SystemKeyMessagesUseTheSameGestureState()
    {
        PredatorKeyState state = new();

        PredatorKeyDecision press = state.Handle(
            PredatorKeyState.SystemKeyDownMessage,
            virtualKey: 0,
            PredatorKeyState.PredatorScanCode,
            flags: 0);
        PredatorKeyDecision release = state.Handle(
            PredatorKeyState.SystemKeyUpMessage,
            virtualKey: 0,
            PredatorKeyState.PredatorScanCode,
            flags: 0);

        Assert.True(press.ShouldSuppress);
        Assert.False(press.ShouldActivate);
        Assert.True(release.ShouldSuppress);
        Assert.True(release.ShouldActivate);
    }

    [Theory]
    [InlineData(PredatorKeyState.LowerIntegrityInjectedFlag)]
    [InlineData(PredatorKeyState.InjectedFlag)]
    public void InjectedEventIsPassedThrough(uint flags)
    {
        PredatorKeyState state = new();

        PredatorKeyDecision decision = state.Handle(
            PredatorKeyState.KeyDownMessage,
            virtualKey: 0,
            PredatorKeyState.PredatorScanCode,
            flags);

        Assert.False(decision.ShouldSuppress);
        Assert.False(decision.ShouldActivate);
    }

    [Fact]
    public void UnicodePacketEventIsPassedThrough()
    {
        PredatorKeyState state = new();

        PredatorKeyDecision decision = state.Handle(
            PredatorKeyState.KeyDownMessage,
            PredatorKeyState.PacketVirtualKey,
            PredatorKeyState.PredatorScanCode,
            flags: 0);

        Assert.False(decision.ShouldSuppress);
        Assert.False(decision.ShouldActivate);
    }

    [Fact]
    public void ProcessLowLevelInputReadsExactOffsetsAndFastPathsOtherScanCodes()
    {
        using PredatorKeySource source = new(new RecordingLogger());
        IntPtr buffer = Marshal.AllocHGlobal(24);
        try
        {
            Assert.Equal(default, source.ProcessLowLevelInput((IntPtr)PredatorKeyState.KeyDownMessage, IntPtr.Zero));

            // Non-Predator scanCode (offset 4) should fast-path out without suppression.
            WriteKbdLlHookStruct(buffer, virtualKey: 0x41, scanCode: 0x1E, flags: 0);
            PredatorKeyDecision unrelated = source.ProcessLowLevelInput(
                (IntPtr)PredatorKeyState.KeyDownMessage,
                buffer);
            Assert.False(unrelated.ShouldSuppress);
            Assert.False(unrelated.ShouldActivate);

            // PacketVirtualKey (offset 0) and InjectedFlag (offset 8) should still pass through.
            WriteKbdLlHookStruct(
                buffer,
                virtualKey: PredatorKeyState.PacketVirtualKey,
                scanCode: PredatorKeyState.PredatorScanCode,
                flags: 0);
            Assert.Equal(
                default,
                source.ProcessLowLevelInput((IntPtr)PredatorKeyState.KeyDownMessage, buffer));

            WriteKbdLlHookStruct(
                buffer,
                virtualKey: 0,
                scanCode: PredatorKeyState.PredatorScanCode,
                flags: PredatorKeyState.InjectedFlag);
            Assert.Equal(
                default,
                source.ProcessLowLevelInput((IntPtr)PredatorKeyState.KeyDownMessage, buffer));

            // Valid Predator key down followed by key up suppresses both and activates on up.
            WriteKbdLlHookStruct(
                buffer,
                virtualKey: 0,
                scanCode: PredatorKeyState.PredatorScanCode,
                flags: 0);
            PredatorKeyDecision down = source.ProcessLowLevelInput(
                (IntPtr)PredatorKeyState.KeyDownMessage,
                buffer);
            PredatorKeyDecision up = source.ProcessLowLevelInput(
                (IntPtr)PredatorKeyState.KeyUpMessage,
                buffer);
            Assert.True(down.ShouldSuppress);
            Assert.False(down.ShouldActivate);
            Assert.True(up.ShouldSuppress);
            Assert.True(up.ShouldActivate);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    [Fact]
    public void StartRunsHookOnDedicatedBackgroundThreadAndDisposeStopsCleanly()
    {
        RecordingLogger logger = new();
        PredatorKeySource source = new(logger);

        try
        {
            Assert.True(source.Start());
            int? firstThreadId = source.HookThreadManagedId;
            Assert.NotNull(firstThreadId);
            Assert.NotEqual(Environment.CurrentManagedThreadId, firstThreadId.Value);

            // Second Start() is idempotent and keeps the existing hook thread.
            Assert.True(source.Start());
            Assert.Equal(firstThreadId, source.HookThreadManagedId);
        }
        finally
        {
            source.Dispose();
        }

        Assert.Null(source.HookThreadManagedId);

        // Second Dispose() is idempotent and Start() after Dispose() throws.
        source.Dispose();
        Assert.Throws<ObjectDisposedException>(() => source.Start());
        Assert.Equal(0, logger.ErrorCount);
    }

    private static void WriteKbdLlHookStruct(IntPtr buffer, uint virtualKey, uint scanCode, uint flags)
    {
        Marshal.WriteInt32(buffer, 0, unchecked((int)virtualKey));
        Marshal.WriteInt32(buffer, 4, unchecked((int)scanCode));
        Marshal.WriteInt32(buffer, 8, unchecked((int)flags));
        Marshal.WriteInt32(buffer, 12, 0);
        Marshal.WriteIntPtr(buffer, 16, IntPtr.Zero);
    }

    private static PredatorKeyDecision Press(PredatorKeyState state) =>
        state.Handle(
            PredatorKeyState.KeyDownMessage,
            virtualKey: 0,
            PredatorKeyState.PredatorScanCode,
            flags: 0);

    private static PredatorKeyDecision Release(PredatorKeyState state) =>
        state.Handle(
            PredatorKeyState.KeyUpMessage,
            virtualKey: 0,
            PredatorKeyState.PredatorScanCode,
            flags: 0);

    private sealed class RecordingLogger : IAppLogger
    {
        private int _errorCount;

        public string LogDirectory => string.Empty;

        public int ErrorCount => Volatile.Read(ref _errorCount);

        public void Info(string message)
        {
        }

        public void LogError(string message, Exception? exception = null) =>
            Interlocked.Increment(ref _errorCount);

        public void Dispose()
        {
        }
    }
}
