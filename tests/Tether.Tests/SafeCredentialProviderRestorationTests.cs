using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Tether.PanicEngine;
using Tether.Shared.Logging;
using Microsoft.Win32;
using Xunit;
namespace Tether.Tests;
public class SafeCredentialProviderRestorationTests
{
    private readonly TestLogger _logger = new();
    private WindowsRegistryPanicStore CreateRegistryPanicStore(string testKey) =>
        new WindowsRegistryPanicStore(
            _logger,
            Registry.CurrentUser,
            testKey,
            FallbackCredentialTestProtector.Wrap,
            FallbackCredentialTestProtector.Unwrap,
            blob => blob.Length >= 4 && blob[0] == (byte)'T' && blob[1] == (byte)'S' &&
                    blob[2] == (byte)'T' && blob[3] == (byte)'1');
    private readonly Guid _provA = Guid.NewGuid();
    private readonly Guid _provB = Guid.NewGuid();
    private readonly Guid _provC = Guid.NewGuid();
    private readonly Guid _tetherProv = SafeCredentialFilterManager.TetherProviderGuid;
    [Fact]
    public void Filter_ProvidersInitiallyVisibleBeforePanicLock_HidesAlternatives_AndRestoresOnlyTetherHidden()
    {
        var store = new InMemoryPanicRestorationStore();
        var manager = new SafeCredentialFilterManager(_logger, store);
        var providers = new[] { _provA, _provB, _tetherProv };
        var allowStates = new[] { true, true, true }; 
        manager.ActivatePanicLock("session-init-vis");
        Assert.True(manager.IsPanicActive);
        manager.ApplyFilter(providers, allowStates);
        Assert.False(allowStates[0], "Provider A should be hidden during Panic Lock");
        Assert.False(allowStates[1], "Provider B should be hidden during Panic Lock");
        Assert.True(allowStates[2], "Tether Credential Provider must remain visible");
        var tracked = manager.GetTrackedProviders();
        var trackA = tracked.FirstOrDefault(p => p.ProviderId == _provA);
        var trackB = tracked.FirstOrDefault(p => p.ProviderId == _provB);
        Assert.NotNull(trackA);
        Assert.True(trackA.OriginalVisibility);
        Assert.True(trackA.HiddenByTether);
        Assert.NotNull(trackB);
        Assert.True(trackB.OriginalVisibility);
        Assert.True(trackB.HiddenByTether);
        manager.DeactivatePanicLock();
        Assert.False(manager.IsPanicActive);
        bool restored = manager.Restore(providers, allowStates);
        Assert.True(restored);
        Assert.True(allowStates[0], "Provider A should be restored to visible");
        Assert.True(allowStates[1], "Provider B should be restored to visible");
        Assert.True(allowStates[2], "Tether Provider remains visible");
    }
    [Fact]
    public void Filter_ProvidersAlreadyHiddenBeforePanicLock_NeverUnhidesOnUnlock()
    {
        var store = new InMemoryPanicRestorationStore();
        var manager = new SafeCredentialFilterManager(_logger, store);
        var providers = new[] { _provA, _provB, _tetherProv };
        var allowStates = new[] { false, false, true }; 
        manager.ActivatePanicLock("session-pre-hidden");
        manager.ApplyFilter(providers, allowStates);
        Assert.False(allowStates[0]);
        Assert.False(allowStates[1]);
        Assert.True(allowStates[2]);
        var tracked = manager.GetTrackedProviders();
        var trackA = tracked.FirstOrDefault(p => p.ProviderId == _provA);
        var trackB = tracked.FirstOrDefault(p => p.ProviderId == _provB);
        Assert.NotNull(trackA);
        Assert.False(trackA.OriginalVisibility);
        Assert.False(trackA.HiddenByTether, "Tether must not claim ownership of pre-hidden provider A");
        Assert.NotNull(trackB);
        Assert.False(trackB.OriginalVisibility);
        Assert.False(trackB.HiddenByTether, "Tether must not claim ownership of pre-hidden provider B");
        manager.DeactivatePanicLock();
        bool restored = manager.Restore(providers, allowStates);
        Assert.True(restored);
        Assert.False(allowStates[0], "Pre-hidden provider A must remain hidden after unlock");
        Assert.False(allowStates[1], "Pre-hidden provider B must remain hidden after unlock");
        Assert.True(allowStates[2]);
    }
    [Fact]
    public void Filter_MixedVisibilityStates_RestoresOnlyTetherHiddenProviders()
    {
        var store = new InMemoryPanicRestorationStore();
        var manager = new SafeCredentialFilterManager(_logger, store);
        var providers = new[] { _provA, _provB, _provC, _tetherProv };
        var allowStates = new[] { true, false, true, true }; 
        manager.ActivatePanicLock("session-mixed");
        manager.ApplyFilter(providers, allowStates);
        Assert.False(allowStates[0]);
        Assert.False(allowStates[1]);
        Assert.False(allowStates[2]);
        Assert.True(allowStates[3]);
        manager.DeactivatePanicLock();
        bool restored = manager.Restore(providers, allowStates);
        Assert.True(restored);
        Assert.True(allowStates[0], "Initially visible provider A must be restored");
        Assert.False(allowStates[1], "Pre-hidden provider B must remain hidden");
        Assert.True(allowStates[2], "Initially visible provider C must be restored");
        Assert.True(allowStates[3], "Tether must remain visible");
    }
    [Fact]
    public void Filter_RepeatedPanicLockActivationAndDeactivation_IsConsistentAndIdempotent()
    {
        var store = new InMemoryPanicRestorationStore();
        var manager = new SafeCredentialFilterManager(_logger, store);
        var providers = new[] { _provA, _provB, _tetherProv };
        for (int cycle = 1; cycle <= 3; cycle++)
        {
            var allowStates = new[] { true, false, true }; 
            manager.ActivatePanicLock($"session-cycle-{cycle}");
            Assert.True(manager.IsPanicActive);
            manager.ApplyFilter(providers, allowStates);
            Assert.False(allowStates[0]);
            Assert.False(allowStates[1]);
            Assert.True(allowStates[2]);
            manager.DeactivatePanicLock();
            Assert.False(manager.IsPanicActive);
            bool r1 = manager.Restore(providers, allowStates);
            Assert.True(r1);
            Assert.True(allowStates[0]);
            Assert.False(allowStates[1]);
            Assert.True(allowStates[2]);
            bool r2 = manager.Restore(providers, allowStates);
            Assert.True(r2);
            Assert.True(allowStates[0]);
            Assert.False(allowStates[1]);
            Assert.True(allowStates[2]);
        }
    }
    [Fact]
    public void Filter_LogonUiReEnumeration_PreservesOriginalStateAndOwnershipAcrossMultipleCalls()
    {
        var store = new InMemoryPanicRestorationStore();
        var manager = new SafeCredentialFilterManager(_logger, store);
        var providers = new[] { _provA, _provB, _tetherProv };
        var allowStates = new[] { true, false, true }; 
        manager.ActivatePanicLock("session-reenum");
        manager.ApplyFilter(providers, allowStates);
        Assert.False(allowStates[0]);
        Assert.False(allowStates[1]);
        Assert.True(allowStates[2]);
        manager.ApplyFilter(providers, allowStates);
        Assert.False(allowStates[0]);
        Assert.False(allowStates[1]);
        Assert.True(allowStates[2]);
        manager.ApplyFilter(providers, allowStates);
        var tracked = manager.GetTrackedProviders();
        var trackA = tracked.First(p => p.ProviderId == _provA);
        Assert.True(trackA.OriginalVisibility, "A's original visibility must still be true");
        Assert.True(trackA.HiddenByTether, "A must still be owned by Tether");
        var trackB = tracked.First(p => p.ProviderId == _provB);
        Assert.False(trackB.OriginalVisibility);
        Assert.False(trackB.HiddenByTether);
        manager.DeactivatePanicLock();
        manager.Restore(providers, allowStates);
        Assert.True(allowStates[0], "A was hid by Tether, must be restored");
        Assert.False(allowStates[1], "B was already hidden before Panic Lock, must stay hidden");
        Assert.True(allowStates[2]);
    }
    [Fact]
    public void Filter_TetherServiceRestartDuringPanicLock_PreservesOwnershipAndRestoresCorrectly()
    {
        var store = new InMemoryPanicRestorationStore();
        var manager1 = new SafeCredentialFilterManager(_logger, store);
        var providers = new[] { _provA, _provB, _tetherProv };
        var allowStates = new[] { true, false, true };
        manager1.ActivatePanicLock("session-survive-restart");
        manager1.ApplyFilter(providers, allowStates);
        Assert.False(allowStates[0]);
        Assert.False(allowStates[1]);
        var manager2 = new SafeCredentialFilterManager(_logger, store);
        Assert.True(manager2.IsPanicActive, "Panic Lock must remain active after restart");
        Assert.Equal("session-survive-restart", manager2.ActiveSessionId);
        manager2.ApplyFilter(providers, allowStates);
        Assert.False(allowStates[0]);
        Assert.False(allowStates[1]);
        manager2.DeactivatePanicLock();
        bool restored = manager2.Restore(providers, allowStates);
        Assert.True(restored);
        Assert.True(allowStates[0], "Provider A must be restored after service restart");
        Assert.False(allowStates[1], "Pre-hidden Provider B must remain hidden after service restart");
        Assert.True(allowStates[2]);
    }
    [Fact]
    public void Filter_InterruptedOrIncompleteRestoration_HandlesGracefullyAndFailsSafely()
    {
        var store = new InMemoryPanicRestorationStore();
        var manager = new SafeCredentialFilterManager(_logger, store);
        var providers = new[] { _provA, _provB, _tetherProv };
        var allowStates = new[] { true, true, true };
        manager.ActivatePanicLock("session-interrupted");
        manager.ApplyFilter(providers, allowStates);
        manager.DeactivatePanicLock();
        var partialProviders = new[] { _provA };
        var partialAllow = new[] { false };
        bool p1 = manager.Restore(partialProviders, partialAllow);
        Assert.True(p1);
        Assert.True(partialAllow[0], "Provider A should be restored in first pass");
        var remainingProviders = new[] { _provB, _tetherProv };
        var remainingAllow = new[] { false, true };
        bool p2 = manager.Restore(remainingProviders, remainingAllow);
        Assert.True(p2);
        Assert.True(remainingAllow[0], "Provider B should be restored in second pass");
        Assert.True(remainingAllow[1]);
        Assert.False(manager.Restore(Array.Empty<Guid>(), new[] { true }));
        Assert.False(manager.Restore(null!, null!));
    }
    [Fact]
    public async Task Filter_ConcurrentFilteringAndUnlockOperations_IsThreadSafeAndRaceFree()
    {
        var store = new InMemoryPanicRestorationStore();
        var manager = new SafeCredentialFilterManager(_logger, store);
        var providers = new[] { _provA, _provB, _provC, _tetherProv };
        var exceptions = new System.Collections.Concurrent.ConcurrentBag<Exception>();
        var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var filterTask = Task.Run(() =>
        {
            while (!cts.IsCancellationRequested)
            {
                try
                {
                    var allow = new[] { true, false, true, true };
                    manager.ApplyFilter(providers, allow);
                    Thread.Sleep(1);
                }
                catch (Exception ex)
                {
                    exceptions.Add(ex);
                }
            }
        });
        var stateToggleTask = Task.Run(() =>
        {
            int counter = 0;
            while (!cts.IsCancellationRequested)
            {
                try
                {
                    if (counter++ % 2 == 0)
                        manager.ActivatePanicLock($"concurrent-sess-{counter}");
                    else
                        manager.DeactivatePanicLock();
                    Thread.Sleep(2);
                }
                catch (Exception ex)
                {
                    exceptions.Add(ex);
                }
            }
        });
        var restoreTask = Task.Run(() =>
        {
            while (!cts.IsCancellationRequested)
            {
                try
                {
                    var allow = new[] { false, false, false, true };
                    manager.Restore(providers, allow);
                    Thread.Sleep(1);
                }
                catch (Exception ex)
                {
                    exceptions.Add(ex);
                }
            }
        });
        await Task.WhenAll(filterTask, stateToggleTask, restoreTask);
        Assert.Empty(exceptions);
    }
    [Fact]
    public void Filter_AttemptsByUnprivilegedProcessesToTamperWithRestorationState_RejectedOrFailSafe()
    {
        var store = new InMemoryPanicRestorationStore();
        var manager = new SafeCredentialFilterManager(_logger, store);
        var providers = new[] { _provA, _tetherProv };
        var allowStates = new[] { true, true };
        manager.ActivatePanicLock("session-tamper-test");
        manager.ApplyFilter(providers, allowStates);
        store.SimulateUnauthorizedAccess = true;
        Assert.False(store.VerifyAccessAcl());
        Assert.Throws<UnauthorizedAccessException>(() => store.Save(new PanicLockSessionState()));
        store.SimulateUnauthorizedAccess = false;
        store.SimulateTampering = true;
        var loaded = store.Load();
        Assert.Null(loaded);
        var tamperSafeManager = new SafeCredentialFilterManager(_logger, store);
        Assert.False(tamperSafeManager.IsPanicActive, "Tampered state must not be trusted");
        var attemptAllow = new[] { false, false };
        bool restoreResult = tamperSafeManager.Restore(providers, attemptAllow);
        Assert.False(restoreResult, "Restoration must fail safely when state cannot be established reliably");
        Assert.False(attemptAllow[0], "Tampered state must not blindly unhide providers");
    }
    [Fact]
    public void Filter_OutsidePanicLock_PreservesIncomingFilteringBehavior()
    {
        var store = new InMemoryPanicRestorationStore();
        var manager = new SafeCredentialFilterManager(_logger, store);
        var providers = new[] { _provA, _provB, _tetherProv };
        var allowStates = new[] { true, false, true }; 
        Assert.False(manager.IsPanicActive);
        manager.ApplyFilter(providers, allowStates);
        Assert.True(allowStates[0]);
        Assert.False(allowStates[1]);
        Assert.True(allowStates[2]);
    }
    [Fact]
    public void Filter_IncomingDenialOnTetherProvider_IsNeverReversed_ByFilterOrRestore()
    {
        var store = new InMemoryPanicRestorationStore();
        var manager = new SafeCredentialFilterManager(_logger, store);
        var providers = new[] { _provA, _tetherProv };
        var allowStates = new[] { true, false }; 
        manager.ActivatePanicLock("session-tether-denied");
        manager.ApplyFilter(providers, allowStates);
        Assert.False(allowStates[0], "Alternative provider hidden during panic");
        Assert.False(allowStates[1], "Existing denial of Tether provider must NEVER be reversed");
        manager.DeactivatePanicLock("session-tether-denied");
        bool restored = manager.Restore(providers, allowStates);
        Assert.True(restored);
        Assert.True(allowStates[0], "Alternative provider restored");
        Assert.False(allowStates[1], "Tether provider denial remains strictly preserved after restore");
    }
    [Fact]
    public void Filter_MultipleCooperatingFilters_PreservesAllPriorDenials()
    {
        var store = new InMemoryPanicRestorationStore();
        var manager = new SafeCredentialFilterManager(_logger, store);
        var providers = new[] { _provA, _provB, _provC, _tetherProv };
        var allowStates = new[] { true, false, true, false };
        manager.ActivatePanicLock("session-cooperating-filters");
        manager.ApplyFilter(providers, allowStates);
        Assert.False(allowStates[0]);
        Assert.False(allowStates[1]);
        Assert.False(allowStates[2]);
        Assert.False(allowStates[3]);
        manager.DeactivatePanicLock("session-cooperating-filters");
        bool restored = manager.Restore(providers, allowStates);
        Assert.True(restored);
        Assert.True(allowStates[0]);
        Assert.False(allowStates[1], "ProvB was denied by prior filter and must remain denied");
        Assert.True(allowStates[2]);
        Assert.False(allowStates[3], "TetherProv was denied by prior filter and must remain denied");
    }
    [Fact]
    public void PanicManager_Lifecycle_SessionAwareTransitions_RejectMismatchedOrStaleEvents()
    {
        var eventBus = new Tether.EventBus.InMemoryEventBus(_logger);
        var store = new InMemoryPanicRestorationStore();
        var filterManager = new SafeCredentialFilterManager(_logger, store);
        var panicManager = new PanicManager(eventBus, _logger, filterManager);
        string activeSession = panicManager.TriggerPanic("session-abc", sequenceNumber: 10);
        Assert.Equal("session-abc", activeSession);
        Assert.True(filterManager.IsPanicActive);
        Assert.Equal("session-abc", panicManager.ActivePanicSessionId);
        bool wrongUnlock = panicManager.ClearPanic("session-wrong", sequenceNumber: 11);
        Assert.False(wrongUnlock);
        Assert.True(filterManager.IsPanicActive, "Panic must remain active after mismatched session unlock attempt");
        bool staleUnlock = panicManager.ClearPanic("session-abc", sequenceNumber: 5);
        Assert.False(staleUnlock);
        Assert.True(filterManager.IsPanicActive, "Panic must remain active after stale sequence unlock attempt");
        bool validUnlock = panicManager.ClearPanic("session-abc", sequenceNumber: 12);
        Assert.True(validUnlock);
        Assert.False(filterManager.IsPanicActive);
        Assert.Null(panicManager.ActivePanicSessionId);
    }
    [Fact]
    public void PanicManager_PersistenceFailure_AbortsActivationAndPropagatesException()
    {
        var eventBus = new Tether.EventBus.InMemoryEventBus(_logger);
        var store = new InMemoryPanicRestorationStore();
        store.SimulateSaveFailure = true; 
        var filterManager = new SafeCredentialFilterManager(_logger, store);
        var panicManager = new PanicManager(eventBus, _logger, filterManager);
        Assert.Throws<System.IO.IOException>(() => panicManager.TriggerPanic("fail-session"));
        Assert.Null(panicManager.ActivePanicSessionId);
        Assert.False(filterManager.IsPanicActive);
    }
    [Fact]
    public void ManagedNativeStateSynchronization_NativeHiddenProvidersMergedOnLoad()
    {
        var store = new InMemoryPanicRestorationStore();
        var manager1 = new SafeCredentialFilterManager(_logger, store);
        manager1.ActivatePanicLock("sess-sync-1");
        store.SimulatedHiddenProviders.Add(_provA);
        var manager2 = new SafeCredentialFilterManager(_logger, store);
        var tracked = manager2.GetTrackedProviders();
        Assert.True(manager2.IsPanicActive);
        var trackA = tracked.FirstOrDefault(p => p.ProviderId == _provA);
        Assert.NotNull(trackA);
        Assert.True(trackA.HiddenByTether);
        Assert.True(trackA.OriginalVisibility);
        var providers = new[] { _provA, _provB, _tetherProv };
        var allowStates = new[] { false, true, true }; 
        manager2.ApplyFilter(providers, allowStates);
        Assert.Contains(_provA, store.SimulatedHiddenProviders);
        Assert.Contains(_provB, store.SimulatedHiddenProviders);
    }
    [Fact]
    public void UnlockAfterNativeOnlyProviderTracking_RestoresExclusivelyTetherHidden()
    {
        var store = new InMemoryPanicRestorationStore();
        var nativeSession = new PanicLockSessionState
        {
            SessionId = "sess-native-only",
            IsPanicActive = true,
            ActivatedAt = DateTimeOffset.UtcNow
        };
        store.Save(nativeSession);
        store.SimulatedHiddenProviders.Add(_provA);
        var manager = new SafeCredentialFilterManager(_logger, store);
        Assert.True(manager.IsPanicActive);
        var providers = new[] { _provA, _provB, _tetherProv };
        var allowStates = new[] { false, false, true }; 
        manager.DeactivatePanicLock("sess-native-only");
        Assert.False(manager.IsPanicActive);
        bool restored = manager.Restore(providers, allowStates);
        Assert.True(restored);
        Assert.True(allowStates[0], "Native-tracked ProvA must be restored upon unlock");
        Assert.False(allowStates[1], "Pre-hidden ProvB must remain hidden");
        Assert.True(allowStates[2]);
    }
    [Fact]
    public void RepeatedActivationDuringExistingPanicSession_IsIdempotentAndPreservesOwnership()
    {
        var eventBus = new Tether.EventBus.InMemoryEventBus(_logger);
        var store = new InMemoryPanicRestorationStore();
        var filterManager = new SafeCredentialFilterManager(_logger, store);
        var panicManager = new PanicManager(eventBus, _logger, filterManager);
        var providers = new[] { _provA, _tetherProv };
        var allowStates = new[] { true, true };
        string session1 = panicManager.TriggerPanic("session-initial", sequenceNumber: 1);
        Assert.Equal("session-initial", session1);
        filterManager.ApplyFilter(providers, allowStates);
        Assert.False(allowStates[0]);
        var tracked1 = filterManager.GetTrackedProviders();
        Assert.Single(tracked1);
        Assert.True(tracked1[0].HiddenByTether);
        string session2 = panicManager.TriggerPanic("session-duplicate", sequenceNumber: 2);
        Assert.Equal("session-initial", session2); 
        Assert.Equal("session-initial", panicManager.ActivePanicSessionId);
        filterManager.ActivatePanicLock("session-another");
        Assert.Equal("session-initial", filterManager.ActiveSessionId);
        var tracked2 = filterManager.GetTrackedProviders();
        Assert.Single(tracked2);
        Assert.Equal(_provA, tracked2[0].ProviderId);
        Assert.True(tracked2[0].HiddenByTether);
        string staleSession = panicManager.TriggerPanic("session-stale", sequenceNumber: 1);
        Assert.Equal("session-initial", staleSession);
    }
    [Fact]
    public void FailedRegistryWritesAndDeletions_PreservesActivePanicStateAndRecoveryInfo()
    {
        var store = new InMemoryPanicRestorationStore();
        var manager = new SafeCredentialFilterManager(_logger, store);
        manager.ActivatePanicLock("sess-fail-deact");
        Assert.True(manager.IsPanicActive);
        store.SimulateSaveFailure = true;
        Assert.Throws<System.IO.IOException>(() => manager.DeactivatePanicLock());
        Assert.True(manager.IsPanicActive, "Panic state must remain active if deactivation cannot be persisted!");
        var eventBus = new Tether.EventBus.InMemoryEventBus(_logger);
        var panicManager = new PanicManager(eventBus, _logger, manager);
        bool unlockResult = panicManager.ClearPanic("sess-fail-deact", sequenceNumber: 5);
        Assert.False(unlockResult);
        Assert.Equal("sess-fail-deact", panicManager.ActivePanicSessionId);
        store.SimulateSaveFailure = false;
        bool validUnlock = panicManager.ClearPanic("sess-fail-deact", sequenceNumber: 6);
        Assert.True(validUnlock);
        Assert.False(manager.IsPanicActive);
        Assert.Null(panicManager.ActivePanicSessionId);
    }
    [Fact]
    public void ProvidersAbsentDuringFirstRestorationEnumeration_RetainedUntilSubsequentRestoration()
    {
        var store = new InMemoryPanicRestorationStore();
        var manager = new SafeCredentialFilterManager(_logger, store);
        var allProviders = new[] { _provA, _provB, _tetherProv };
        var allAllow = new[] { true, true, true };
        manager.ActivatePanicLock("sess-partial-enum");
        manager.ApplyFilter(allProviders, allAllow);
        manager.DeactivatePanicLock("sess-partial-enum");
        var pass1Providers = new[] { _provA, _tetherProv };
        var pass1Allow = new[] { false, true };
        bool r1 = manager.Restore(pass1Providers, pass1Allow);
        Assert.True(r1);
        Assert.True(pass1Allow[0], "ProvA must be restored in first pass");
        var trackedAfterPass1 = manager.GetTrackedProviders();
        Assert.Single(trackedAfterPass1);
        Assert.Equal(_provB, trackedAfterPass1[0].ProviderId);
        Assert.True(trackedAfterPass1[0].HiddenByTether);
        var pass2Providers = new[] { _provB, _tetherProv };
        var pass2Allow = new[] { false, true };
        bool r2 = manager.Restore(pass2Providers, pass2Allow);
        Assert.True(r2);
        Assert.True(pass2Allow[0], "ProvB must be restored in second pass");
        var trackedFinal = manager.GetTrackedProviders();
        Assert.Empty(trackedFinal);
    }
    [Fact]
    public void ThirdPartyDenialIntroducedAfterTetherHidesProvider_PreservesDenial()
    {
        var store = new InMemoryPanicRestorationStore();
        var manager = new SafeCredentialFilterManager(_logger, store);
        var providers = new[] { _provA, _provB, _tetherProv };
        var allowStates = new[] { true, true, true };
        manager.ActivatePanicLock("sess-3rdparty");
        manager.ApplyFilter(providers, allowStates);
        Assert.False(allowStates[0]);
        Assert.False(allowStates[1]);
        bool revoked = manager.RecordIndependentDenial(_provB);
        Assert.True(revoked);
        manager.DeactivatePanicLock("sess-3rdparty");
        bool restored = manager.Restore(providers, allowStates);
        Assert.True(restored);
        Assert.True(allowStates[0], "ProvA must be restored");
        Assert.False(allowStates[1], "ProvB must remain denied after third-party denial was introduced");
        Assert.True(allowStates[2]);
    }
    [Fact]
    public void ServiceRestartDuringActivationAndDeactivation_PreservesSessionState()
    {
        var store = new InMemoryPanicRestorationStore();
        var m1 = new SafeCredentialFilterManager(_logger, store);
        m1.ActivatePanicLock("sess-restart-active");
        var provs = new[] { _provA, _tetherProv };
        var allow = new[] { true, true };
        m1.ApplyFilter(provs, allow);
        var m2 = new SafeCredentialFilterManager(_logger, store);
        Assert.True(m2.IsPanicActive, "Must preserve active panic state across restart");
        Assert.Equal("sess-restart-active", m2.ActiveSessionId);
        Assert.Single(m2.GetTrackedProviders());
        m2.DeactivatePanicLock("sess-restart-active");
        Assert.False(m2.IsPanicActive);
        var m3 = new SafeCredentialFilterManager(_logger, store);
        Assert.False(m3.IsPanicActive);
        Assert.Equal("sess-restart-active", m3.ActiveSessionId);
        Assert.Single(m3.GetTrackedProviders());
        Assert.Equal(_provA, m3.GetTrackedProviders()[0].ProviderId);
        bool restored = m3.Restore(provs, allow);
        Assert.True(restored);
        Assert.True(allow[0]);
    }
    [Fact]
    public void WindowsRegistryPanicStore_FailureSafeDeactivation_WritesIsPanicActiveLast()
    {
        const string testKey = @"Software\Tether\TestAtomicDeactivation";
        Registry.CurrentUser.DeleteSubKeyTree(testKey, false);
        try
        {
            var store = CreateRegistryPanicStore(testKey);
            var manager = new SafeCredentialFilterManager(_logger, store);
            var providers = new[] { _provA, _tetherProv };
            var allowStates = new[] { true, true };
            manager.ActivatePanicLock("sess-atomic-deact");
            manager.ApplyFilter(providers, allowStates);
            using (var key = Registry.CurrentUser.OpenSubKey(testKey, false))
            {
                Assert.NotNull(key);
                Assert.Equal(1, key.GetValue("IsPanicActive"));
            }
            manager.DeactivatePanicLock("sess-atomic-deact");
            using (var key = Registry.CurrentUser.OpenSubKey(testKey, false))
            {
                Assert.NotNull(key);
                Assert.Equal(0, key.GetValue("IsPanicActive"));
                Assert.NotNull(key.GetValue("SessionData"));
                Assert.NotNull(key.GetValue("IntegrityDigest"));
            }
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(testKey, false);
        }
    }
    [Fact]
    public void WindowsRegistryPanicStore_MissingOrMalformedIsPanicActive_RefusesRestoration()
    {
        const string testKey = @"Software\Tether\TestMalformedActive";
        Registry.CurrentUser.DeleteSubKeyTree(testKey, false);
        try
        {
            var store = CreateRegistryPanicStore(testKey);
            var manager = new SafeCredentialFilterManager(_logger, store);
            manager.ActivatePanicLock("sess-malformed-active");
            var providers = new[] { _provA, _tetherProv };
            var allowStates = new[] { true, true };
            manager.ApplyFilter(providers, allowStates);
            using (var key = Registry.CurrentUser.OpenSubKey(testKey, true))
            {
                Assert.NotNull(key);
                key.SetValue("IsPanicActive", "malformed_string_val", RegistryValueKind.String);
            }
            var loaded = store.Load();
            Assert.Null(loaded);
            var newManager = new SafeCredentialFilterManager(_logger, store);
            Assert.False(newManager.IsPanicActive);
            Assert.Empty(newManager.GetTrackedProviders());
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(testKey, false);
        }
    }
    [Fact]
    public void WindowsRegistryPanicStore_PartialWritesToSessionDataAndIntegrityDigest_RefusesRestoration()
    {
        const string testKey = @"Software\Tether\TestPartialWrites";
        Registry.CurrentUser.DeleteSubKeyTree(testKey, false);
        try
        {
            var store = CreateRegistryPanicStore(testKey);
            var manager = new SafeCredentialFilterManager(_logger, store);
            manager.ActivatePanicLock("sess-partial-write");
            var providers = new[] { _provA, _tetherProv };
            var allowStates = new[] { true, true };
            manager.ApplyFilter(providers, allowStates);
            using (var key = Registry.CurrentUser.OpenSubKey(testKey, true))
            {
                Assert.NotNull(key);
                var digest = key.GetValue("IntegrityDigest") as byte[];
                Assert.NotNull(digest);
                digest[0] ^= 0xFF; 
                key.SetValue("IntegrityDigest", digest, RegistryValueKind.Binary);
            }
            var loaded = store.Load();
            Assert.Null(loaded);
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(testKey, false);
        }
    }
    [Fact]
    public void WindowsRegistryPanicStore_ManagedRestorationOfNativeOnlyOwnershipRecords_RemovesFromRegistry()
    {
        const string testKey = @"Software\Tether\TestNativeOnlyRestore";
        Registry.CurrentUser.DeleteSubKeyTree(testKey, false);
        try
        {
            var store = CreateRegistryPanicStore(testKey);
            var manager = new SafeCredentialFilterManager(_logger, store);
            manager.ActivatePanicLock("sess-native-restore");
            using (var key = Registry.CurrentUser.OpenSubKey(testKey, true))
            {
                Assert.NotNull(key);
                key.SetValue("HiddenProviders", new[] { _provB.ToString("B") }, RegistryValueKind.MultiString);
            }
            var restartedManager = new SafeCredentialFilterManager(_logger, store);
            Assert.True(restartedManager.IsPanicActive);
            var tracked = restartedManager.GetTrackedProviders();
            Assert.Contains(tracked, p => p.ProviderId == _provB);
            restartedManager.DeactivatePanicLock("sess-native-restore");
            var restoreProvs = new[] { _provB, _tetherProv };
            var restoreAllow = new[] { false, true };
            bool restored = restartedManager.Restore(restoreProvs, restoreAllow);
            Assert.True(restored);
            Assert.True(restoreAllow[0]);
            using (var key = Registry.CurrentUser.OpenSubKey(testKey, false))
            {
                Assert.NotNull(key);
                var hiddenAfter = key.GetValue("HiddenProviders") as string[];
                Assert.True(hiddenAfter == null || !hiddenAfter.Any(s => s.Contains(_provB.ToString())));
            }
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(testKey, false);
        }
    }
    [Fact]
    public void WindowsRegistryPanicStore_StaleOwnershipRecordsAfterSuccessfulRestoration_NotResurrectedBySave()
    {
        const string testKey = @"Software\Tether\TestNoResurrection";
        Registry.CurrentUser.DeleteSubKeyTree(testKey, false);
        try
        {
            var store = CreateRegistryPanicStore(testKey);
            var manager = new SafeCredentialFilterManager(_logger, store);
            manager.ActivatePanicLock("sess-resurrect");
            var providers = new[] { _provA, _tetherProv };
            var allowStates = new[] { true, true };
            manager.ApplyFilter(providers, allowStates);
            manager.DeactivatePanicLock("sess-resurrect");
            bool restored = manager.Restore(providers, allowStates);
            Assert.True(restored);
            Assert.True(allowStates[0]);
            var session = store.Load();
            Assert.NotNull(session);
            Assert.Contains(_provA.ToString("D"), session.RestoredProviders);
            store.Save(session);
            using (var key = Registry.CurrentUser.OpenSubKey(testKey, false))
            {
                Assert.NotNull(key);
                var hiddenAfter = key.GetValue("HiddenProviders") as string[];
                Assert.True(hiddenAfter == null || !hiddenAfter.Any(s => s.Contains(_provA.ToString())));
            }
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(testKey, false);
        }
    }
    [Fact]
    public void InMemoryStore_Simulation_UnexpectedAceAndUnauthorizedAllow_Rejected()
    {
        var store = new InMemoryPanicRestorationStore();
        Assert.True(store.VerifyAccessAcl());
        store.SimulateUnexpectedAce = true;
        Assert.False(store.VerifyAccessAcl(), "Must reject unexpected ACE type");
        store.SimulateUnexpectedAce = false;
        store.SimulateUnauthorizedAllow = true;
        Assert.False(store.VerifyAccessAcl(), "Must reject unauthorized allow ACE");
        store.SimulateUnauthorizedAllow = false;
        store.SimulatePartialWriteSessionData = true;
        var state = new PanicLockSessionState { SessionId = "test", IsPanicActive = true };
        Assert.Throws<System.IO.IOException>(() => store.Save(state));
    }
}
