using Harbor.Ui.App.ViewModels;
using Harbor.Abstractions.Models;
using Harbor.TestKit;
using Microsoft.Extensions.Logging.Abstractions;
using System.Collections.Immutable;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;

using Harbor.Ui.App.State;
using Harbor.Ui.Framework.State;
namespace Harbor.Ui.App.Tests;

/// <summary>
///     Tests for <see cref="ChatViewModelBase" /> selector projections.
/// </summary>
/// <remarks>
///     The double this file used to carry — a <c>TestChatViewModel</c> with an
///     <c>OnStoreChangedCallCount</c> — and the <c>TestDispatcherAdapter</c>
///     five files shared, both moved to <c>Harbor.TestKit</c> in #1549:
///     <see cref="CountingChatViewModelStub" /> and
///     <see cref="TestDispatcherAdapter" />.
/// </remarks>
public class ChatViewModelBaseTests
{
    [Test]
    public async Task Constructor_DeclaresExpectedSelectors()
    {
        var dispatcher = new TestDispatcherAdapter();
        var vm = new CountingChatViewModelStub(dispatcher, NullLogger.Instance);

        var state = new HarborUiState
        {
            Ui = FrameworkUiState.Empty,
            Workspace = HarborWorkspaceState.Empty with {
                Input = new InputModel("world", ImmutableArray<string>.Empty, -1)
            },
            Chat = ChatDomainState.Empty with
            {
                IsStreaming = true,
                IsAgentRunning = true,
                Active = new ActiveMessage("hello", string.Empty)
            }
        };

        vm.ApplySelectors(state);

        await Assert.That(vm.IsStreaming).IsTrue();
        await Assert.That(vm.IsAgentRunning).IsTrue();
        await Assert.That(vm.StreamingBuffer).IsEqualTo("hello");
        await Assert.That(vm.InputText).IsEqualTo("world");
        await Assert.That(vm.IsThinking).IsFalse();
        await Assert.That(vm.StatusMessage).IsEqualTo("Streaming response…");
    }

    [Test]
    public async Task ApplySelectors_UpdatesProperties_WhenStateChanges()
    {
        var dispatcher = new TestDispatcherAdapter();
        var vm = new CountingChatViewModelStub(dispatcher, NullLogger.Instance);

        vm.ApplySelectors(new HarborUiState
        {
            Chat = ChatDomainState.Empty with
            {
                IsAgentRunning = false,
                IsStreaming = false
            }
        });
        await Assert.That(vm.IsAgentRunning).IsFalse();
        await Assert.That(vm.StatusMessage).IsEqualTo("Idle");

        vm.ApplySelectors(new HarborUiState
        {
            Chat = ChatDomainState.Empty with
            {
                IsAgentRunning = true,
                IsStreaming = false
            }
        });
        await Assert.That(vm.IsAgentRunning).IsTrue();
        await Assert.That(vm.StatusMessage).IsEqualTo("Agent is running…");
    }

    [Test]
    public async Task DistinctUntilChanged_SkipsDuplicateValues()
    {
        var dispatcher = new TestDispatcherAdapter();
        var vm = new CountingChatViewModelStub(dispatcher, NullLogger.Instance);

        int applyCount = 0;
        vm.RegisterSelector(s => s.Chat.IsStreaming, v => applyCount++);

        vm.ApplySelectors(new HarborUiState
        {
            Chat = ChatDomainState.Empty with
            {
                IsStreaming = true
            }
        });
        vm.ApplySelectors(new HarborUiState
        {
            Chat = ChatDomainState.Empty with
            {
                IsStreaming = true
            }
        });

        await Assert.That(applyCount).IsEqualTo(1);
    }

    [Test]
    public async Task DistinctUntilChanged_AppliesOnChangedValue()
    {
        var dispatcher = new TestDispatcherAdapter();
        var vm = new CountingChatViewModelStub(dispatcher, NullLogger.Instance);

        int applyCount = 0;
        bool lastValue = false;
        vm.RegisterSelector(s => s.Chat.IsStreaming, v =>
        {
            applyCount++;
            lastValue = v;
        });

        vm.ApplySelectors(new HarborUiState
        {
            Chat = ChatDomainState.Empty with
            {
                IsStreaming = false
            }
        });
        vm.ApplySelectors(new HarborUiState
        {
            Chat = ChatDomainState.Empty with
            {
                IsStreaming = true
            }
        });
        vm.ApplySelectors(new HarborUiState
        {
            Chat = ChatDomainState.Empty with
            {
                IsStreaming = true
            }
        });

        await Assert.That(applyCount).IsEqualTo(2);
        await Assert.That(lastValue).IsTrue();
    }

    [Test]
    public async Task OnStoreChanged_CallsApplySelectors()
    {
        var dispatcher = new TestDispatcherAdapter();
        var vm = new CountingChatViewModelStub(dispatcher, NullLogger.Instance);

        var state = new HarborUiState
        {
            Ui = FrameworkUiState.Empty,
            Workspace = HarborWorkspaceState.Empty with {
                Input = new InputModel("input", ImmutableArray<string>.Empty, -1)
            },
            Chat = ChatDomainState.Empty with
            {
                IsStreaming = true,
                IsAgentRunning = true,
                Active = new ActiveMessage("test", string.Empty)
            }
        };

        vm.TriggerStoreChanged(state);

        await Assert.That(vm.OnStoreChangedCallCount).IsEqualTo(1);
        await Assert.That(vm.IsStreaming).IsTrue();
        await Assert.That(vm.StreamingBuffer).IsEqualTo("test");
        await Assert.That(vm.InputText).IsEqualTo("input");
    }

    [Test]
    public async Task StateChanged_Event_TriggersSelectors()
    {
        var dispatcher = new TestDispatcherAdapter();
        var vm = new CountingChatViewModelStub(dispatcher, NullLogger.Instance);

        var state = new HarborUiState
        {
            Chat = ChatDomainState.Empty with
            {
                IsStreaming = true,
                IsAgentRunning = false
            }
        };
        dispatcher.Raise(state);

        await Assert.That(vm.IsStreaming).IsTrue();
        await Assert.That(vm.OnStoreChangedCallCount).IsEqualTo(1);
    }

    [Test]
    public async Task Selectors_ProjectDerivedValues()
    {
        var dispatcher = new TestDispatcherAdapter();
        var vm = new CountingChatViewModelStub(dispatcher, NullLogger.Instance);

        vm.ApplySelectors(new HarborUiState
        {
            Chat = ChatDomainState.Empty with
            {
                IsAgentRunning = true,
                IsStreaming = false
            }
        });
        await Assert.That(vm.IsThinking).IsTrue();
        await Assert.That(vm.StatusMessage).IsEqualTo("Agent is running…");

        vm.ApplySelectors(new HarborUiState
        {
            Chat = ChatDomainState.Empty with
            {
                IsAgentRunning = true,
                IsStreaming = true
            }
        });
        await Assert.That(vm.IsThinking).IsFalse();
        await Assert.That(vm.StatusMessage).IsEqualTo("Streaming response…");

        vm.ApplySelectors(new HarborUiState
        {
            Chat = ChatDomainState.Empty with
            {
                IsAgentRunning = false,
                IsStreaming = false
            }
        });
        await Assert.That(vm.IsThinking).IsFalse();
        await Assert.That(vm.StatusMessage).IsEqualTo("Idle");
    }

    [Test]
    public async Task StreamingBuffer_UsesTextBufferOrEmpty()
    {
        var dispatcher = new TestDispatcherAdapter();
        var vm = new CountingChatViewModelStub(dispatcher, NullLogger.Instance);

        vm.ApplySelectors(new HarborUiState
        {
            Chat = ChatDomainState.Empty with
            {
                Active = new ActiveMessage("buffer", string.Empty)
            }
        });
        await Assert.That(vm.StreamingBuffer).IsEqualTo("buffer");

        vm.ApplySelectors(new HarborUiState
        {
            Chat = ChatDomainState.Empty with
            {
                Active = ActiveMessage.Empty
            }
        });
        await Assert.That(vm.StreamingBuffer).IsEqualTo(string.Empty);
    }
}
