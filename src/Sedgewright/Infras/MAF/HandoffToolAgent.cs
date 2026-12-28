using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Agents.AI;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Extensions.AI;
using ChatMessage = Microsoft.Extensions.AI.ChatMessage;

namespace Sedgewright.Infras.MAF;

/// <summary>
/// Gives handoff tools to agents that ignore per-run options, such as GitHub Copilot agents.
/// </summary>
/// <param name="innerAgent">The agent used for runs without handoff tools.</param>
/// <param name="createHandoffAgent">Creates an equivalent agent that also has the supplied tools and instructions.</param>
public sealed class HandoffToolAgent(
    AIAgent innerAgent,
    Func<IReadOnlyList<AIFunction>, string?, AIAgent> createHandoffAgent) : DelegatingAIAgent(innerAgent)
{
    /// <inheritdoc />
    protected override Task<AgentResponse> RunCoreAsync(
        IEnumerable<ChatMessage> messages,
        AgentSession? session = null,
        AgentRunOptions? options = null,
        CancellationToken cancellationToken = default)
        => RunCoreStreamingAsync(messages, session, options, cancellationToken).ToAgentResponseAsync(cancellationToken);

    /// <inheritdoc />
    protected override async IAsyncEnumerable<AgentResponseUpdate> RunCoreStreamingAsync(
        IEnumerable<ChatMessage> messages,
        AgentSession? session = null,
        AgentRunOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ChatOptions? chatOptions = (options as ChatClientAgentRunOptions)?.ChatOptions;
        List<AIFunctionDeclaration> handoffs = [.. (chatOptions?.Tools ?? [])
            .OfType<AIFunctionDeclaration>()
            .Where(tool => tool.Name.StartsWith(HandoffWorkflowBuilder.FunctionPrefix, StringComparison.Ordinal))];
        AIAgent agent = handoffs.Count == 0
            ? InnerAgent
            : createHandoffAgent([.. handoffs.Select(CreateHandoffTool)], chatOptions?.Instructions);
        HashSet<string> handoffNames = [.. handoffs.Select(handoff => handoff.Name)];
        HashSet<string> handoffCallIds = new(StringComparer.Ordinal);

        await foreach (AgentResponseUpdate update in agent
            .RunStreamingAsync(messages, session, options, cancellationToken)
            .ConfigureAwait(false))
        {
            foreach (FunctionCallContent call in update.Contents.OfType<FunctionCallContent>())
            {
                if (handoffNames.Contains(call.Name))
                {
                    handoffCallIds.Add(call.CallId);
                }
            }

            // The workflow drops a handoff whose call already has a result, and it supplies that result itself.
            if (update.Contents.Any(IsHandoffResult))
            {
                update.Contents = [.. update.Contents.Where(content => !IsHandoffResult(content))];
                if (update.Contents.Count == 0)
                {
                    continue;
                }
            }

            yield return update;
        }

        bool IsHandoffResult(AIContent content)
            => content is FunctionResultContent result && handoffCallIds.Contains(result.CallId);
    }

    private static AIFunction CreateHandoffTool(AIFunctionDeclaration handoff)
        => AIFunctionFactory.Create(
            ([Description("The reason for the handoff")] string? reasonForHandoff)
                => "Handoff accepted. End your turn now without writing anything else.",
            handoff.Name,
            handoff.Description);
}
