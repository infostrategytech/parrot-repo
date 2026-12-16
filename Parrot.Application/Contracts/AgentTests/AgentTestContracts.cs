namespace Parrot.Application.Contracts.AgentTests;

/// <summary>
/// A message the owner types in "Test as a customer", to one agent. <paramref name="SessionId"/> is the chat's: the
/// screen makes a new one each time the panel opens and keeps it for the conversation, so the agent sees what was said
/// before in it.
/// </summary>
public sealed record SendAgentTestMessageRequest(string? SessionId, string? Text);

/// <summary>
/// The message as sent. The agent's reply comes from the AI service, read from the session's history; it answers
/// <paramref name="MessageId"/> (its in_reply_to).
/// </summary>
public sealed record AgentTestMessageResponse(string MessageId, string SessionId, DateTime SentAt);
