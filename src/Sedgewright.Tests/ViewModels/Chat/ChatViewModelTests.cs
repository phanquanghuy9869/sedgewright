using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CSharpFunctionalExtensions;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;
using Sedgewright.Apps.Abstractions;
using Sedgewright.Apps.UseCases;
using Sedgewright.Entities;
using Sedgewright.Infras.MAF.Extensions;
using Sedgewright.Models;
using Sedgewright.ViewModels.Chat;

namespace Sedgewright.Tests.ViewModels.Chat;

[TestFixture]
public sealed class ChatViewModelTests
{
    private const string FailureSummary = "The chat turn failed.";

    [Test]
    public void SendCommand_SeparatesWorkflowActivityAndGroupsTextByResponseIdentity()
    {
        FakeChatService chatService = new(
            () => Task.FromResult(UnitResult.Success<IApplicationError>()),
            async (onIntermediateUpdate, _) =>
            {
                Func<IntermediateUpdate, Task> update = onIntermediateUpdate ?? throw new InvalidOperationException("Intermediate callback was not provided.");
                await update(new IntermediateUpdate(
                    "Writer",
                    "Started working.",
                    false,
                    IntermediateUpdateKind.ExecutorStarted,
                    "writer-executor"));
                await update(new IntermediateUpdate(
                    "Writer",
                    "First ",
                    false,
                    ResponseId: "response-1",
                    MessageId: "message-1"));
                await update(new IntermediateUpdate(
                    "Writer",
                    "response.",
                    false,
                    ResponseId: "response-1",
                    MessageId: "message-1"));
                await update(new IntermediateUpdate(
                    "Writer",
                    "Separate response.",
                    false,
                    ResponseId: "response-2",
                    MessageId: "message-2"));
            });
        ChatViewModel viewModel = CreateViewModel(chatService);

        viewModel.SendCommand.Execute(null);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.WorkflowActivities, Is.Empty);
            Assert.That(viewModel.TimelineItems.Where(item => item.IsActivity).Select(item => item.Activity!.Update), Is.EqualTo(["Turn started.", "Started working.", "Turn completed."]));
            Assert.That(viewModel.StreamingMessages, Is.Empty);
            MessageModel[] writerMessages = viewModel.TimelineItems
                .Where(item => item.Message?.AuthorLabel == "Writer")
                .Select(item => item.Message!)
                .ToArray();
            Assert.That(writerMessages.Select(message => message.Content).ToArray(), Is.EqualTo(["First response.", "Separate response."]));
            ChatTimelineItem firstResponse = viewModel.TimelineItems.Single(item => item.Message?.Content == "First response.");
            ChatTimelineItem secondResponse = viewModel.TimelineItems.Single(item => item.Message?.Content == "Separate response.");
            Assert.That(viewModel.TimelineItems.IndexOf(firstResponse), Is.LessThan(viewModel.TimelineItems.IndexOf(secondResponse)));
        }
    }

    [Test]
    public async Task SelectingAgent_RestoresPersistedMessagesAndActivitiesInTranscriptOrder()
    {
        Guid runId = Guid.NewGuid();
        DateTime timestamp = DateTime.UtcNow;
        FakeChatService chatService = new(
            () => Task.FromResult(UnitResult.Success<IApplicationError>()))
        {
            Transcript =
            [
                new AgentChatMessageEvent(0, runId, 1, timestamp, true, "Question", null),
                new AgentChatActivityEvent(
                    0,
                    runId,
                    2,
                    timestamp,
                    new IntermediateUpdate("Test agent", "Used a tool.", false, IntermediateUpdateKind.ToolCall)),
                new AgentChatMessageEvent(0, runId, 3, timestamp, false, "Answer", "Test agent"),
            ],
        };
        ChatViewModel viewModel = CreateViewModel(chatService);

        await WaitForTranscriptAsync(viewModel, 3);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.TimelineItems[0].Message?.Content, Is.EqualTo("Question"));
            Assert.That(viewModel.TimelineItems[1].Activity?.Update, Is.EqualTo("Used a tool."));
            Assert.That(viewModel.TimelineItems[2].Message?.Content, Is.EqualTo("Answer"));
        }
    }

    [Test]
    public void SendCommand_HidesUsageAndShowsProviderReasoningByDefault()
    {
        FakeChatService chatService = new(
            () => Task.FromResult(UnitResult.Success<IApplicationError>()),
            async (onIntermediateUpdate, onFinalOutput) =>
            {
                Func<IntermediateUpdate, Task> update = onIntermediateUpdate ?? throw new InvalidOperationException("Intermediate callback was not provided.");
                await update(new IntermediateUpdate("Writer", "Tokens reported: input 12, output 8, total 20.", false, IntermediateUpdateKind.Usage));
                await update(new IntermediateUpdate("Writer", "provider reasoning that is not opted in", false, IntermediateUpdateKind.Reasoning));
                Func<List<MessageModel>, Task> complete = onFinalOutput ?? throw new InvalidOperationException("Final-output callback was not provided.");
                await complete([new MessageModel(false, "Final answer.", DateTime.UtcNow, "Writer")]);
            });
        ChatViewModel viewModel = CreateViewModel(chatService);

        viewModel.SendCommand.Execute(null);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.TimelineItems.Any(item => item.Activity?.Kind == IntermediateUpdateKind.Usage), Is.False);
            MessageModel reasoningMessage = viewModel.TimelineItems.Single(item => item.Message?.IsReasoning == true).Message!;
            Assert.That(reasoningMessage.Content, Is.EqualTo("provider reasoning that is not opted in"));
            Assert.That(reasoningMessage.IsInProgress, Is.False);
        }
    }

    [Test]
    public void SendCommand_GroupsProviderReasoningAsOneMessage()
    {
        FakeChatService chatService = new(
            () => Task.FromResult(UnitResult.Success<IApplicationError>()),
            async (onIntermediateUpdate, onFinalOutput) =>
            {
                Func<IntermediateUpdate, Task> update = onIntermediateUpdate ?? throw new InvalidOperationException("Intermediate callback was not provided.");
                await update(new IntermediateUpdate(
                    "Writer",
                    "First ",
                    false,
                    IntermediateUpdateKind.Reasoning,
                    ResponseId: "response-1",
                    MessageId: "message-1"));
                await update(new IntermediateUpdate(
                    "Writer",
                    "second thought.",
                    false,
                    IntermediateUpdateKind.Reasoning,
                    ResponseId: "response-1",
                    MessageId: "message-1"));
                await update(new IntermediateUpdate("Writer", "Tokens reported: total 20.", false, IntermediateUpdateKind.Usage));
                Func<List<MessageModel>, Task> complete = onFinalOutput ?? throw new InvalidOperationException("Final-output callback was not provided.");
                await complete([new MessageModel(false, "Final answer.", DateTime.UtcNow, "Writer")]);
            });
        ChatViewModel viewModel = CreateViewModel(chatService);

        viewModel.SendCommand.Execute(null);

        MessageModel reasoningMessage = viewModel.TimelineItems.Single(item => item.Message?.IsReasoning == true).Message!;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(reasoningMessage.Content, Is.EqualTo("First second thought."));
            Assert.That(reasoningMessage.AuthorLabel, Does.Contain("provider-supplied"));
            Assert.That(reasoningMessage.IsInProgress, Is.False);
            Assert.That(viewModel.TimelineItems.Any(item => item.Activity?.Kind == IntermediateUpdateKind.Usage), Is.False);
        }
    }

    [Test]
    public void MessageModel_UsesThinkingLabelForStreamingReasoning()
    {
        MessageModel reasoningMessage = new(false, "Considering the request...", DateTime.UtcNow, "Writer")
        {
            IsReasoning = true,
            IsInProgress = true,
        };
        MessageModel assistantMessage = new(false, "Forming a response...", DateTime.UtcNow, "Writer")
        {
            IsInProgress = true,
        };

        using (Assert.EnterMultipleScope())
        {
            Assert.That(reasoningMessage.InProgressLabel, Is.EqualTo("thinking..."));
            Assert.That(assistantMessage.InProgressLabel, Is.EqualTo("streaming..."));
        }

        reasoningMessage.IsInProgress = false;
        Assert.That(reasoningMessage.InProgressLabel, Is.EqualTo("thinking..."));
    }

    [Test]
    public void SendCommand_PromotesStreamedMessageAndKeepsActivityInTimelineOrder()
    {
        FakeChatService chatService = new(
            () => Task.FromResult(UnitResult.Success<IApplicationError>()),
            async (onIntermediateUpdate, onFinalOutput) =>
            {
                Func<IntermediateUpdate, Task> update = onIntermediateUpdate ?? throw new InvalidOperationException("Intermediate callback was not provided.");
                await update(new IntermediateUpdate("Writer", "The answer.", false, ResponseId: "response-1", MessageId: "message-1"));
                await update(new IntermediateUpdate("Workflow", "A tool was automatically approved.", false, IntermediateUpdateKind.ApprovalAutoApproved));

                Func<List<MessageModel>, Task> complete = onFinalOutput ?? throw new InvalidOperationException("Final-output callback was not provided.");
                await complete([new MessageModel(false, "The answer.", DateTime.UtcNow, "Writer")]);
            });
        ChatViewModel viewModel = CreateViewModel(chatService);

        viewModel.SendCommand.Execute(null);

        ChatTimelineItem answer = viewModel.TimelineItems.Single(item => item.Message?.Content == "The answer.");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.TimelineItems.Count(item => item.Message?.Content == "The answer."), Is.EqualTo(1));
            Assert.That(viewModel.TimelineItems.Where(item => item.IsActivity).Select(item => item.Activity!.Kind), Is.EqualTo([IntermediateUpdateKind.RunStarted, IntermediateUpdateKind.RunCompleted]));
            Assert.That(viewModel.WorkflowActivities, Is.Empty);
            Assert.That(answer.Message?.IsInProgress, Is.False);
            Assert.That(viewModel.StreamingMessages, Is.Empty);
            Assert.That(viewModel.StatusText, Is.EqualTo("Completed Test agent."));
            Assert.That(viewModel.TimelineItems.Last(item => item.Message is not null).Message?.Content, Is.EqualTo("The answer."));
        }
    }

    [Test]
    public void SendCommand_DoesNotShowAnOldTurnAfterSwitchingTargets()
    {
        ChatViewModel? viewModel = null;
        FakeChatService chatService = new(
            () => Task.FromResult(UnitResult.Success<IApplicationError>()),
            async (onIntermediateUpdate, onFinalOutput) =>
            {
                Func<IntermediateUpdate, Task> update = onIntermediateUpdate ?? throw new InvalidOperationException("Intermediate callback was not provided.");
                await update(new IntermediateUpdate("Writer", "Old tool", false, IntermediateUpdateKind.ToolCall, CallId: "old")
                {
                    ToolName = "Search",
                });
                viewModel!.SelectedChatTarget = new ConcurrentOrchestration { Id = 1, Name = "Parallel workers" };
                await update(new IntermediateUpdate("Writer", "Late result", false, IntermediateUpdateKind.ToolResult, CallId: "old"));
                Func<List<MessageModel>, Task> complete = onFinalOutput ?? throw new InvalidOperationException("Final-output callback was not provided.");
                await complete([new MessageModel(false, "Old answer", DateTime.UtcNow, "Writer")]);
            });
        viewModel = CreateViewModel(chatService);

        viewModel.SendCommand.Execute(null);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.TimelineItems, Has.Count.EqualTo(1));
            Assert.That(viewModel.TimelineItems[0].Message?.Content, Is.EqualTo("What are you looking for?"));
            Assert.That(viewModel.StatusText, Is.EqualTo("Ready to chat."));
        }
    }

    [Test]
    public void SendCommand_CancelsPendingLiveToolsAndKeepsCancellationStatus()
    {
        ChatViewModel? viewModel = null;
        string? statusAfterProgress = null;
        FakeChatService chatService = new(
            () => Task.FromException<UnitResult<IApplicationError>>(new OperationCanceledException()),
            async (onIntermediateUpdate, _) =>
            {
                Func<IntermediateUpdate, Task> update = onIntermediateUpdate ?? throw new InvalidOperationException("Intermediate callback was not provided.");
                await update(new IntermediateUpdate("Writer", "Raw tool request", false, IntermediateUpdateKind.ToolCall,
                    CallId: "pending", Details: "Arguments: search terms")
                {
                    ToolName = "Search",
                });
                viewModel!.CancelCommand.Execute(null);
                await update(new IntermediateUpdate("Writer", "Another step", false, IntermediateUpdateKind.Progress));
                statusAfterProgress = viewModel.StatusText;
            });
        viewModel = CreateViewModel(chatService);

        viewModel.SendCommand.Execute(null);

        IntermediateUpdate canceled = viewModel.TimelineItems.Single(item => item.Activity?.Kind == IntermediateUpdateKind.RunCanceled).Activity!;
        IntermediateUpdate interrupted = viewModel.TimelineItems.Single(item => item.Activity?.Kind == IntermediateUpdateKind.ToolCall).Activity!;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(statusAfterProgress, Is.EqualTo("Canceling the current chat turn..."));
            Assert.That(viewModel.StatusText, Is.EqualTo("The chat turn was canceled."));
            Assert.That(canceled.PayloadPreview, Does.Contain("1 tool observed"));
            Assert.That(interrupted.ActivitySummary, Is.EqualTo("Search: interrupted"));
            Assert.That(interrupted.Details, Does.Contain("Arguments: search terms"));
        }
    }

    [TestCase(true)]
    [TestCase(false)]
    public void SendCommand_GroupsToolDetailsAndSummarizesReportedUsage(bool isAgentChat)
    {
        const string command = "echo tool-details";
        string output = $"{new string('x', 8192)} end of output";
        IntermediateUpdate request = new FunctionCallContent("shared", "shell", new Dictionary<string, object?> { ["command"] = command })
            .ToActivityUpdate("Worker", "writer", responseId: "request")!;
        IntermediateUpdate success = new FunctionResultContent("shared", output)
            .ToActivityUpdate("Worker", "writer", responseId: "result")!;
        FakeChatService chatService = new(
            () => Task.FromResult(UnitResult.Success<IApplicationError>()),
            async (onIntermediateUpdate, _) =>
            {
                Func<IntermediateUpdate, Task> update = onIntermediateUpdate ?? throw new InvalidOperationException("Intermediate callback was not provided.");
                await update(request);
                await update(new IntermediateUpdate("Worker", "Build was requested.", false, IntermediateUpdateKind.ToolCall, "editor",
                    CallId: "shared") { ToolName = "Build" });
                await update(success);
                await update(success);
                await update(success with { ExecutorId = "editor", IsError = true, Details = "Error: Build failed" });
                await update(success with { CallId = "late", Details = "Result: Found matches" });
                IntermediateUpdate lateRequest = request with { CallId = "late", ToolName = "Search", Details = "Arguments: search terms" };
                await update(lateRequest);
                await update(lateRequest);
                await update(success with { CallId = null, Details = "Result: No matching request" });
                await update(new UsageContent(new UsageDetails { InputTokenCount = 15, OutputTokenCount = 5 })
                    .ToActivityUpdate("Worker", "writer", responseId: "result")!);
                await update(new UsageContent(new UsageDetails { InputTokenCount = 20, OutputTokenCount = 10 })
                    .ToActivityUpdate("Worker", "writer", responseId: "result")!);
                await update(new UsageContent(new UsageDetails { InputTokenCount = 7, OutputTokenCount = 4, TotalTokenCount = 12 })
                    .ToActivityUpdate("Worker", "editor", responseId: "result")!);
            });
        ChatViewModel viewModel = CreateViewModel(chatService);
        if (!isAgentChat)
        {
            viewModel.SelectedChatTarget = new ConcurrentOrchestration { Id = 1, Name = "Parallel workers" };
        }

        viewModel.SendCommand.Execute(null);

        IntermediateUpdate[] tools = [.. viewModel.TimelineItems.Select(item => item.Activity)
            .OfType<IntermediateUpdate>().Where(activity => activity.Kind == IntermediateUpdateKind.ToolResult)];
        IntermediateUpdate summary = viewModel.TimelineItems.Single(item => item.Activity?.Kind == IntermediateUpdateKind.RunCompleted).Activity!;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(tools.Select(tool => tool.Update), Is.EqualTo(["shell", "Build", "Search", "Tool | completed (no call ID)"]));
            Assert.That(tools.Select(tool => tool.IsError), Is.EqualTo([false, true, false, false]));
            Assert.That(tools[0].PayloadPreview, Does.EndWith(" s"));
            Assert.That(tools[0].HasDetails, Is.True);
            Assert.That(tools[0].Details, Is.EqualTo($"Tool: shell{Environment.NewLine}{Environment.NewLine}{request.Details}{Environment.NewLine}{Environment.NewLine}{success.Details}"));
            Assert.That(tools[0].Details, Does.Contain(command).And.Contain(output));
            Assert.That(tools[0].ActivitySummary, Does.Not.Contain(command).And.Not.Contain(output));
            Assert.That(tools[1].Details, Is.EqualTo("Tool: Build" + Environment.NewLine + Environment.NewLine + "Error: Build failed"));
            Assert.That(tools[2].PayloadPreview, Is.Null);
            Assert.That(tools[2].Details, Is.EqualTo($"Tool: Search{Environment.NewLine}{Environment.NewLine}Arguments: search terms{Environment.NewLine}{Environment.NewLine}Result: Found matches"));
            Assert.That(tools[3].Details, Is.EqualTo("Result: No matching request"));
            Assert.That(summary.PayloadPreview, Does.Contain("3 tools observed").And.EndWith("42 tokens reported (27 input, 14 output)"));
        }
    }

    [TestCase(true, "37 tokens reported (27 input, ? output)")]
    [TestCase(false, "Tokens reported: 27 input, ? output")]
    public void SendCommand_DoesNotPresentAnIncompleteTokenSplitAsATurnTotal(bool hasTotal, string expectedUsage)
    {
        FakeChatService chatService = new(
            () => Task.FromResult(UnitResult.Success<IApplicationError>()),
            async (onIntermediateUpdate, _) =>
            {
                Func<IntermediateUpdate, Task> update = onIntermediateUpdate ?? throw new InvalidOperationException("Intermediate callback was not provided.");
                await update(new UsageContent(new UsageDetails { InputTokenCount = 20, OutputTokenCount = 10 })
                    .ToActivityUpdate("Worker", "writer", responseId: "first")!);
                await update(new UsageContent(new UsageDetails { InputTokenCount = 7, TotalTokenCount = hasTotal ? 7 : null })
                    .ToActivityUpdate("Worker", "writer", responseId: "second")!);
            });
        ChatViewModel viewModel = CreateViewModel(chatService);

        viewModel.SendCommand.Execute(null);

        IntermediateUpdate summary = viewModel.TimelineItems.Single(item => item.Activity?.Kind == IntermediateUpdateKind.RunCompleted).Activity!;
        Assert.That(summary.PayloadPreview, Does.EndWith(expectedUsage));
    }

    [Test]
    public void SendCommand_TracksOverlappingExecutorsAndReplacesTheStatusLine()
    {
        ChatViewModel? viewModel = null;
        List<string> observedStatus = [];
        FakeChatService chatService = new(
            () => Task.FromResult(UnitResult.Success<IApplicationError>()),
            async (onIntermediateUpdate, _) =>
            {
                Func<IntermediateUpdate, Task> update = onIntermediateUpdate ?? throw new InvalidOperationException("Intermediate callback was not provided.");
                await update(new IntermediateUpdate("Writer", "Started", false, IntermediateUpdateKind.ExecutorStarted, "writer"));
                await update(new IntermediateUpdate("Editor", "Started", false, IntermediateUpdateKind.ExecutorStarted, "editor"));
                observedStatus.Add(viewModel!.StatusText);
                await update(new IntermediateUpdate("Editor", "Finished", false, IntermediateUpdateKind.ExecutorCompleted, "editor"));
                observedStatus.Add(viewModel.StatusText);
                await update(new IntermediateUpdate("Planner", "Untrusted intent text", false, IntermediateUpdateKind.Progress));
                observedStatus.Add(viewModel.StatusText);
            });
        viewModel = CreateViewModel(chatService);
        viewModel.SelectedChatTarget = new ConcurrentOrchestration { Id = 1, Name = "Parallel workers" };

        viewModel.SendCommand.Execute(null);

        Assert.That(observedStatus, Is.EqualTo(["Editor is working...", "Writer is working...", "Planning next steps..."]));
    }

    [Test]
    public void SendCommand_RetainsPlansHidesApprovalsAndCapsOtherActivities()
    {
        FakeChatService chatService = new(
            () => Task.FromResult(UnitResult.Success<IApplicationError>()),
            async (onIntermediateUpdate, onFinalOutput) =>
            {
                Func<IntermediateUpdate, Task> update = onIntermediateUpdate ?? throw new InvalidOperationException("Intermediate callback was not provided.");
                await update(new IntermediateUpdate("Planner", "Initial plan", false, IntermediateUpdateKind.Plan));
                for (int index = 1; index <= 52; index++)
                {
                    await update(new IntermediateUpdate("Worker", "Tool result", false, IntermediateUpdateKind.ToolResult, CallId: $"call-{index}")
                    {
                        ToolName = $"Tool activity {index}.",
                    });
                }

                await update(new IntermediateUpdate("Workflow", "Approval requested.", false, IntermediateUpdateKind.ApprovalRequested));
                await update(new IntermediateUpdate("Workflow", "Approval decided.", false, IntermediateUpdateKind.ApprovalDecided));
                await update(new IntermediateUpdate("Workflow", "Tool auto-approved.", false, IntermediateUpdateKind.ApprovalAutoApproved));
                await update(new IntermediateUpdate("Workflow", "Plan auto-approved.", false, IntermediateUpdateKind.PlanAutoApproved));
                await update(new IntermediateUpdate("Planner", "Revised plan", false, IntermediateUpdateKind.Replan));

                Func<List<MessageModel>, Task> complete = onFinalOutput ?? throw new InvalidOperationException("Final-output callback was not provided.");
                await complete([new MessageModel(false, "Final answer.", DateTime.UtcNow, "Worker")]);
            });
        ChatViewModel viewModel = CreateViewModel(chatService);

        viewModel.SendCommand.Execute(null);

        IntermediateUpdate[] retainedActivities = viewModel.TimelineItems
            .Where(item => item.IsActivity)
            .Select(item => item.Activity!)
            .ToArray();
        ChatTimelineItem revisedPlan = viewModel.TimelineItems.Single(item => item.Activity?.Update == "Revised plan");
        ChatTimelineItem finalAnswer = viewModel.TimelineItems.Single(item => item.Message?.Content == "Final answer.");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(retainedActivities.Select(activity => activity.Update), Is.EqualTo([
                "Initial plan",
                .. Enumerable.Range(4, 49).Select(index => $"Tool activity {index}."),
                "Revised plan",
                "Turn completed.",
            ]));
            Assert.That(retainedActivities.Count(activity => activity.Kind is not IntermediateUpdateKind.Plan and not IntermediateUpdateKind.Replan), Is.EqualTo(50));
            Assert.That(retainedActivities.Single(activity => activity.Kind == IntermediateUpdateKind.RunCompleted).PayloadPreview,
                Does.Contain("52 tools observed"));
            Assert.That(retainedActivities.Any(activity => activity.Kind is IntermediateUpdateKind.ApprovalRequested or IntermediateUpdateKind.ApprovalDecided or IntermediateUpdateKind.ApprovalAutoApproved or IntermediateUpdateKind.PlanAutoApproved), Is.False);
            Assert.That(viewModel.TimelineItems.IndexOf(revisedPlan), Is.LessThan(viewModel.TimelineItems.IndexOf(finalAnswer)));
            Assert.That(viewModel.TimelineItems.Last(item => item.Message is not null).Message?.Content, Is.EqualTo("Final answer."));
            Assert.That(viewModel.WorkflowActivities, Is.Empty);
        }
    }

    [Test]
    public void SendCommand_AppliesActivityLimitIndependentlyPerTurn()
    {
        int turn = 0;
        FakeChatService chatService = new(
            () => Task.FromResult(UnitResult.Success<IApplicationError>()),
            async (onIntermediateUpdate, onFinalOutput) =>
            {
                int currentTurn = ++turn;
                Func<IntermediateUpdate, Task> update = onIntermediateUpdate ?? throw new InvalidOperationException("Intermediate callback was not provided.");
                await update(new IntermediateUpdate("Planner", $"Turn {currentTurn} plan", false, IntermediateUpdateKind.Plan));
                for (int index = 1; index <= 51; index++)
                {
                    await update(new IntermediateUpdate("Worker", "Tool result", false, IntermediateUpdateKind.ToolResult, CallId: $"call-{index}")
                    {
                        ToolName = $"Turn {currentTurn} event {index}",
                    });
                }

                await update(new IntermediateUpdate("Worker", "Usage", false, IntermediateUpdateKind.Usage) { ReportedTokenCount = 30 });
                if (currentTurn == 2)
                {
                    await update(new IntermediateUpdate("Worker", "Usage", false, IntermediateUpdateKind.Usage) { ReportedTokenCount = 50 });
                }

                Func<List<MessageModel>, Task> complete = onFinalOutput ?? throw new InvalidOperationException("Final-output callback was not provided.");
                await complete([new MessageModel(false, $"Turn {currentTurn} answer", DateTime.UtcNow, "Worker")]);
            });
        ChatViewModel viewModel = CreateViewModel(chatService);

        viewModel.SendCommand.Execute(null);
        viewModel.InputText = "Second prompt";
        viewModel.SendCommand.Execute(null);

        string[] retainedUpdates = viewModel.TimelineItems
            .Where(item => item.Activity is not null)
            .Select(item => item.Activity!.Update)
            .ToArray();
        using (Assert.EnterMultipleScope())
        {
            foreach (int currentTurn in new[] { 1, 2 })
            {
                Assert.That(retainedUpdates, Does.Contain($"Turn {currentTurn} plan"));
                Assert.That(retainedUpdates, Does.Contain($"Turn {currentTurn} event 3"));
                Assert.That(retainedUpdates, Does.Contain($"Turn {currentTurn} event 4"));
                Assert.That(retainedUpdates, Does.Contain($"Turn {currentTurn} event 5"));
                Assert.That(retainedUpdates, Does.Contain($"Turn {currentTurn} event 6"));
                Assert.That(retainedUpdates, Does.Contain("Turn completed."));
                Assert.That(retainedUpdates, Does.Not.Contain($"Turn {currentTurn} event 1"));
                Assert.That(retainedUpdates, Does.Not.Contain($"Turn {currentTurn} event 2"));
            }

            Assert.That(viewModel.TimelineItems.Any(item => item.Message?.Content == "Turn 1 answer"), Is.True);
            Assert.That(viewModel.TimelineItems.Last(item => item.Message is not null).Message?.Content, Is.EqualTo("Turn 2 answer"));
            string?[] summaries = [.. viewModel.TimelineItems.Where(item => item.Activity?.Kind == IntermediateUpdateKind.RunCompleted)
                .Select(item => item.Activity!.PayloadPreview)];
            Assert.That(summaries, Has.Length.EqualTo(2));
            if (summaries.Length == 2)
            {
                Assert.That(summaries[0], Does.Contain("51 tools observed").And.Contain("30 tokens reported"));
                Assert.That(summaries[1], Does.Contain("51 tools observed").And.Not.Contain("tokens"));
            }

            Assert.That(viewModel.WorkflowActivities, Is.Empty);
        }
    }

    [Test]
    public void SendCommand_WhenServiceReturnsExceptionError_AddsCollapsedErrorWithFullDetails()
    {
        InvalidOperationException exception = new("Sensitive exception message.");
        FakeChatService chatService = new(() => Task.FromResult(
            UnitResult.Failure<IApplicationError>(new ExceptionError([exception.Message], exception))));
        ChatViewModel viewModel = CreateViewModel(chatService);

        viewModel.SendCommand.Execute(null);

        MessageModel message = viewModel.TimelineItems.Last(item => item.Message is not null).Message!;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(message.Content, Is.EqualTo(FailureSummary));
            Assert.That(message.IsError, Is.True);
            Assert.That(message.ErrorDetails, Does.Contain(exception.Message));
            Assert.That(message.ErrorDetails, Does.Contain(nameof(InvalidOperationException)));
            Assert.That(message.IsExpanded, Is.False);
            Assert.That(viewModel.StatusText, Is.EqualTo(FailureSummary));
            Assert.That(viewModel.TimelineItems.Single(item => item.Activity?.Kind == IntermediateUpdateKind.RunFailed).Activity!.PayloadPreview,
                Does.EndWith(" s"));
        }
    }

    [Test]
    public void SendCommand_WhenServiceReturnsDetailedInvalidOperationError_HidesDetailsUntilExpanded()
    {
        const string diagnostics = "Sensitive executor exception and stack trace.";
        InvalidOperationError error = new(["Executor 'MagenticOrchestrator' failed."])
        {
            Details = diagnostics,
        };
        FakeChatService chatService = new(() => Task.FromResult(
            UnitResult.Failure<IApplicationError>(error)));
        ChatViewModel viewModel = CreateViewModel(chatService);

        viewModel.SendCommand.Execute(null);

        MessageModel message = viewModel.TimelineItems.Last(item => item.Message is not null).Message!;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(message.Content, Is.EqualTo(FailureSummary));
            Assert.That(message.Content, Does.Not.Contain(diagnostics));
            Assert.That(message.ErrorDetails, Is.EqualTo(diagnostics));
            Assert.That(message.IsExpanded, Is.False);
            Assert.That(viewModel.StatusText, Is.EqualTo(FailureSummary));
        }
    }

    [Test]
    public void SendCommand_WhenServiceThrows_AddsCollapsedErrorWithFullDetails()
    {
        InvalidOperationException exception = new("Sensitive thrown exception.");
        FakeChatService chatService = new(() => Task.FromException<UnitResult<IApplicationError>>(exception));
        ChatViewModel viewModel = CreateViewModel(chatService);

        viewModel.SendCommand.Execute(null);

        MessageModel message = viewModel.TimelineItems.Last(item => item.Message is not null).Message!;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(message.Content, Is.EqualTo(FailureSummary));
            Assert.That(message.IsError, Is.True);
            Assert.That(message.ErrorDetails, Does.Contain(exception.Message));
            Assert.That(message.IsExpanded, Is.False);
            Assert.That(viewModel.StatusText, Is.EqualTo(FailureSummary));
        }
    }

    [Test]
    public void SendCommand_WhenServiceReturnsNonExceptionError_PreservesFailureMessage()
    {
        const string failure = "The selected agent is unavailable.";
        FakeChatService chatService = new(() => Task.FromResult(
            UnitResult.Failure<IApplicationError>(new GenericError([failure]))));
        ChatViewModel viewModel = CreateViewModel(chatService);

        viewModel.SendCommand.Execute(null);

        MessageModel message = viewModel.TimelineItems.Last(item => item.Message is not null).Message!;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(message.Content, Is.EqualTo(failure));
            Assert.That(message.IsError, Is.False);
            Assert.That(message.ErrorDetails, Is.Null);
            Assert.That(viewModel.StatusText, Is.EqualTo(failure));
        }
    }

    [Test]
    public void SendCommand_WhenWorkflowIsCanceled_AddsOneCanceledRow()
    {
        FakeChatService chatService = new(
            () => Task.FromException<UnitResult<IApplicationError>>(new OperationCanceledException()));
        ChatViewModel viewModel = CreateViewModel(chatService);
        viewModel.SelectedChatTarget = new ConcurrentOrchestration { Id = 1, Name = "Parallel workers" };

        viewModel.SendCommand.Execute(null);

        Assert.That(
            viewModel.TimelineItems.Where(item => item.IsActivity).Select(item => item.Activity!.Update),
            Is.EqualTo(["Turn started.", "Turn canceled."]));
    }

    [Test]
    public void SendCommand_WhenWorkflowFails_AddsOneFailedRowBeforeTheErrorMessage()
    {
        const string failure = "The workflow is unavailable.";
        FakeChatService chatService = new(() => Task.FromResult(
            UnitResult.Failure<IApplicationError>(new GenericError([failure]))));
        ChatViewModel viewModel = CreateViewModel(chatService);
        viewModel.SelectedChatTarget = new ConcurrentOrchestration { Id = 1, Name = "Parallel workers" };

        viewModel.SendCommand.Execute(null);

        ChatTimelineItem failedRow = viewModel.TimelineItems.Single(
            item => item.Activity?.Kind == IntermediateUpdateKind.RunFailed);
        ChatTimelineItem errorMessage = viewModel.TimelineItems.Single(item => item.Message?.Content == failure);
        Assert.That(
            viewModel.TimelineItems.IndexOf(failedRow),
            Is.LessThan(viewModel.TimelineItems.IndexOf(errorMessage)));
    }

    [Test]
    public void NewSessionCommand_CreatesAgentSessionAndResetsChatScreen()
    {
        FakeChatSessionService sessionService = new();
        FakeAgentSessionCoordinator coordinator = new();
        ChatViewModel viewModel = CreateViewModel(
            new FakeChatService(() => Task.FromResult(UnitResult.Success<IApplicationError>())),
            sessionService,
            coordinator);
        viewModel.TimelineItems.Add(ChatTimelineItem.ForMessage(
            new MessageModel(true, "Old prompt", DateTime.UtcNow)));

        viewModel.NewSessionCommand.Execute(null);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(coordinator.CreatedAgentDefinitionIds, Is.EqualTo([1]));
            Assert.That(sessionService.SavedTarget, Is.SameAs(viewModel.SelectedChatTarget));
            Assert.That(viewModel.InputText, Is.Empty);
            Assert.That(viewModel.TimelineItems, Has.Count.EqualTo(1));
            Assert.That(viewModel.TimelineItems[0].Message?.Content, Is.EqualTo("What are you looking for?"));
        }
    }

    [Test]
    public void NewSessionLoadingFeedback_HidesButtonAndDisablesCommand()
    {
        ChatViewModel viewModel = CreateViewModel(new FakeChatService(
            () => Task.FromResult(UnitResult.Success<IApplicationError>())));

        Assert.That(viewModel.IsNewSessionButtonVisible, Is.True);

        viewModel.LoadingFeedback.Begin("Starting a new session...");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.IsNewSessionButtonVisible, Is.False);
            Assert.That(viewModel.NewSessionCommand.CanExecute(null), Is.False);
        }

        viewModel.LoadingFeedback.Complete();

        Assert.That(viewModel.IsNewSessionButtonVisible, Is.True);
    }

    [Test]
    public async Task InitializeAsync_RestoresLastSelectedTarget()
    {
        AgentDefinition expectedTarget = new()
        {
            Id = 7,
            Name = "Restored agent",
            Description = "Previously selected agent",
            Model = "test-model",
        };
        FakeChatSessionService sessionService = new() { RestoredTarget = expectedTarget };
        FakeChatService chatService = new(() => Task.FromResult(UnitResult.Success<IApplicationError>()));
        ChatViewModel viewModel = new(
            new FakeChatTargetDialogService(),
            sessionService,
            new FakeAgentSessionCoordinator(),
            chatService,
            CreateTurnStrategies(chatService, new FakeAgentSessionCoordinator()),
            NullLogger<ChatViewModel>.Instance);

        await viewModel.InitializeAsync();

        Assert.That(viewModel.SelectedChatTarget, Is.SameAs(expectedTarget));
    }

    [Test]
    public void NewSessionCommand_ResetsWorkflowTranscriptAndRetainsWorkflowSelection()
    {
        SequentialOrchestration workflow = new()
        {
            Id = 12,
            Name = "Test workflow",
        };
        FakeChatSessionService sessionService = new();
        FakeChatService chatService = new(() => Task.FromResult(UnitResult.Success<IApplicationError>()));
        ChatViewModel viewModel = new(
            new FakeChatTargetDialogService(),
            sessionService,
            new FakeAgentSessionCoordinator(),
            chatService,
            CreateTurnStrategies(chatService, new FakeAgentSessionCoordinator()),
            NullLogger<ChatViewModel>.Instance)
        {
            SelectedChatTarget = workflow,
            InputText = "Old workflow prompt",
        };
        viewModel.TimelineItems.Add(ChatTimelineItem.ForMessage(
            new MessageModel(true, "Old workflow prompt", DateTime.UtcNow)));

        viewModel.NewSessionCommand.Execute(null);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(sessionService.SavedTarget, Is.SameAs(workflow));
            Assert.That(viewModel.SelectedChatTarget, Is.SameAs(workflow));
            Assert.That(viewModel.InputText, Is.Empty);
            Assert.That(viewModel.TimelineItems, Has.Count.EqualTo(1));
            Assert.That(viewModel.TimelineItems[0].Message?.Content, Is.EqualTo("What are you looking for?"));
        }
    }

    private static IChatTurnStrategy[] CreateTurnStrategies(
        FakeChatService chatService,
        IAgentSessionCoordinator agentSessionCoordinator)
        => [new AgentChatTurnStrategy(chatService, agentSessionCoordinator), new WorkflowChatTurnStrategy(chatService)];

    private static ChatViewModel CreateViewModel(FakeChatService chatService)
        => CreateViewModel(chatService, new FakeChatSessionService(), new FakeAgentSessionCoordinator());

    private static ChatViewModel CreateViewModel(FakeChatService chatService, IChatSessionService chatSessionService)
        => CreateViewModel(chatService, chatSessionService, new FakeAgentSessionCoordinator());

    private static ChatViewModel CreateViewModel(
        FakeChatService chatService,
        IChatSessionService chatSessionService,
        IAgentSessionCoordinator agentSessionCoordinator)
    {
        ChatViewModel viewModel = new(
            new FakeChatTargetDialogService(),
            chatSessionService,
            agentSessionCoordinator,
            chatService,
            CreateTurnStrategies(chatService, agentSessionCoordinator),
            NullLogger<ChatViewModel>.Instance)
        {
            SelectedChatTarget = new AgentDefinition
            {
                Id = 1,
                Name = "Test agent",
                Description = "Test agent description",
                Model = "test-model",
            },
            InputText = "Test prompt",
        };
        return viewModel;
    }

    private static async Task WaitForTranscriptAsync(ChatViewModel viewModel, int expectedCount)
    {
        for (int attempt = 0; attempt < 100; attempt++)
        {
            if (viewModel.TimelineItems.Count == expectedCount
                && viewModel.TimelineItems[0].Message?.Content == "Question")
            {
                return;
            }

            await Task.Delay(10);
        }

        Assert.Fail("The persisted agent transcript was not loaded.");
    }

    private sealed class FakeChatSessionService : IChatSessionService
    {
        public IChatTarget? RestoredTarget { get; init; }

        public IChatTarget? SavedTarget { get; private set; }

        public Task<Result<IChatTarget?, IApplicationError>> RestoreLastTargetAsync(
            CancellationToken cancellationToken = default)
            => Task.FromResult(Result.Success<IChatTarget?, IApplicationError>(RestoredTarget));

        public Task<UnitResult<IApplicationError>> SaveLastTargetAsync(
            IChatTarget? target,
            CancellationToken cancellationToken = default)
        {
            SavedTarget = target;
            return Task.FromResult(UnitResult.Success<IApplicationError>());
        }
    }

    private sealed class FakeAgentSessionCoordinator : IAgentSessionCoordinator
    {
        public List<int> CreatedAgentDefinitionIds { get; } = [];

        public Maybe<AgentRuntime> ActiveAgentRuntime => Maybe<AgentRuntime>.None;

        public Task<UnitResult<IApplicationError>> CreateNewAgentSessionAsync(
            AgentDefinition agentDefinition,
            CancellationToken cancellationToken = default)
        {
            CreatedAgentDefinitionIds.Add(agentDefinition.Id);
            return Task.FromResult(UnitResult.Success<IApplicationError>());
        }

        public Task<Result<AgentRuntime, IApplicationError>> RestoreAgentSessionAsync(
            int sessionId,
            int agentDefinitionId,
            CancellationToken cancellationToken = default)
            => Task.FromResult(Result.Failure<AgentRuntime, IApplicationError>(
                new InvalidOperationError(["Fake session restoration is not configured."])));

        public Task<UnitResult<IApplicationError>> PersistActiveAgentSessionAsync(
            AgentRuntime runtime,
            CancellationToken cancellationToken = default)
            => Task.FromResult(UnitResult.Success<IApplicationError>());

        public ValueTask DisposeAsync()
            => ValueTask.CompletedTask;
    }

    private sealed class FakeChatTargetDialogService : IChatTargetDialogService
    {
        public Task<IChatTarget?> ShowAsync(IChatTarget? selectedTarget = null)
            => Task.FromResult<IChatTarget?>(null);
    }

    private sealed class FakeChatService(
        Func<Task<UnitResult<IApplicationError>>> sendAsync,
        Func<Func<IntermediateUpdate, Task>?, Func<List<MessageModel>, Task>?, Task>? publishUpdates = null)
        : IAgentChatService, IWorkflowChatService
    {
        public async Task<UnitResult<IApplicationError>> SendAsync(
            IOrchestration selectedTarget,
            string prompt,
            Func<IntermediateUpdate, Task>? onIntermediateUpdate = null,
            Func<List<MessageModel>, Task>? onFinalOutput = null,
            Func<ToolApprovalRequestModel, Task<bool>>? onApprovalRequired = null,
            CancellationToken cancellationToken = default)
        {
            return await SendWorkflowTurnAsync(onIntermediateUpdate, onFinalOutput);
        }

        public async Task<UnitResult<IApplicationError>> SendAsync(
            AgentDefinition selectedTarget,
            string prompt,
            Func<AgentChatEvent, Task>? onEvent = null,
            Func<ToolApprovalRequestModel, Task<bool>>? onApprovalRequired = null,
            CancellationToken cancellationToken = default)
        {
            Guid runId = Guid.NewGuid();
            long sequenceNumber = 0;

            async Task PublishAsync(AgentChatEvent runEvent)
            {
                AgentChatEvent sequencedEvent = runEvent switch
                {
                    AgentChatMessageEvent messageEvent => messageEvent with { SequenceNumber = ++sequenceNumber },
                    AgentChatActivityEvent activityEvent => activityEvent with { SequenceNumber = ++sequenceNumber },
                    _ => throw new InvalidOperationException("Unknown agent chat event type."),
                };

                if (onEvent is not null)
                {
                    await onEvent(sequencedEvent);
                }
            }

            await PublishAsync(new AgentChatMessageEvent(0, runId, 0, DateTime.UtcNow, true, prompt, null));
            await PublishAsync(new AgentChatActivityEvent(
                0,
                runId,
                0,
                DateTime.UtcNow,
                new IntermediateUpdate("Test agent", "Turn started.", false, IntermediateUpdateKind.RunStarted)));

            UnitResult<IApplicationError> result = await SendWorkflowTurnAsync(
                onIntermediateUpdate: update => PublishAsync(
                    new AgentChatActivityEvent(0, runId, 0, DateTime.UtcNow, update)),
                onFinalOutput: async messages =>
                {
                    foreach (MessageModel message in messages)
                    {
                        await PublishAsync(new AgentChatMessageEvent(
                            0,
                            runId,
                            0,
                            message.Timestamp,
                            message.IsUser,
                            message.Content,
                            message.AuthorLabel,
                            IsError: message.IsError,
                            ErrorDetails: message.ErrorDetails));
                    }
                });

            IntermediateUpdate terminalActivity = result.IsSuccess
                ? new IntermediateUpdate("Test agent", "Turn completed.", false, IntermediateUpdateKind.RunCompleted)
                : new IntermediateUpdate("Test agent", "The chat turn failed.", true, IntermediateUpdateKind.RunFailed);
            await PublishAsync(new AgentChatActivityEvent(0, runId, 0, DateTime.UtcNow, terminalActivity));

            if (result.IsFailure)
            {
                string failureText = result.Error.Messages.Length > 0
                    ? string.Join(" | ", result.Error.Messages)
                    : "The chat turn failed.";
                string? failureDetails = result.Error switch
                {
                    ExceptionError exceptionError => exceptionError.Exception.ToString(),
                    InvalidOperationError { Details: string details } when !string.IsNullOrWhiteSpace(details) => details,
                    _ => null,
                };
                await PublishAsync(new AgentChatMessageEvent(
                    0,
                    runId,
                    0,
                    DateTime.UtcNow,
                    false,
                    failureDetails is null ? failureText : "The chat turn failed.",
                    "Test agent",
                    IsError: failureDetails is not null,
                    ErrorDetails: failureDetails));
            }

            return result;
        }

        private async Task<UnitResult<IApplicationError>> SendWorkflowTurnAsync(
            Func<IntermediateUpdate, Task>? onIntermediateUpdate,
            Func<List<MessageModel>, Task>? onFinalOutput)
        {
            if (publishUpdates is not null)
            {
                await publishUpdates(onIntermediateUpdate, onFinalOutput);
            }

            return await sendAsync();
        }

        public List<AgentChatEvent> Transcript { get; set; } = [];

        public Task<Result<List<AgentChatEvent>, IApplicationError>> GetSelectedAgentSessionTranscriptAsync(
            AgentDefinition selectedTarget,
            CancellationToken cancellationToken = default)
            => Task.FromResult(Result.Success<List<AgentChatEvent>, IApplicationError>(Transcript));

        public Task<Result<List<MessageModel>, IApplicationError>> GetSelectedAgentSessionMessagesAsync(
            AgentDefinition selectedTarget,
            CancellationToken cancellationToken = default)
            => Task.FromResult(Result.Success<List<MessageModel>, IApplicationError>([]));
    }
}
