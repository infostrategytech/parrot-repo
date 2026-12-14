namespace Parrot.SharedComponents.DesignSystem;

/// <summary>Who is speaking in a chat bubble, which sets its colours (ChatBubble).</summary>
public enum ChatBubbleTone
{
    /// <summary>A customer, or someone testing as one: white.</summary>
    Customer,
    /// <summary>An AI agent: light teal.</summary>
    Agent,
    /// <summary>The business, a person on the team: solid teal.</summary>
    Team,
}

/// <summary>Which side of the chat a bubble sits on, and where its point and face are (ChatBubble).</summary>
public enum ChatBubbleSide
{
    Start,
    End,
}
