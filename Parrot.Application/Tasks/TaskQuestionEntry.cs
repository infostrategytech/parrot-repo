using Parrot.Domain.Entities;

namespace Parrot.Application.Tasks;

/// <summary>A question with what it needs from its task: the number it's addressed by and the conversation that limits who reaches it.</summary>
public sealed record TaskQuestionEntry(WorkTaskQuestion Question, int TaskNumber, Guid? ConnectionId, string? Sender);
