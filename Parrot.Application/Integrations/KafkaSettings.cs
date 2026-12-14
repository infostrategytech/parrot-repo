namespace Parrot.Application.Integrations;

public class KafkaSettings
{
    public const string SectionName = "Kafka";

    public string BootstrapServers { get; set; } = "localhost:9092";
    public string ConsumerGroupId { get; set; } = "whatsapp-ingestor";

    /// <summary>Where the webhooks publish each <c>InboundMessage</c>, keyed by conversation.</summary>
    public string InboundTopic { get; set; } = "messages.inbound";

    /// <summary>Where a <c>MessagePersisted</c> event goes once a message is stored, keyed by conversation.</summary>
    public string PersistedTopic { get; set; } = "messages.persisted";

    /// <summary>Where the message worker puts inbound messages it can never process, with the reason in a header.</summary>
    public string InboundDeadLetterTopic { get; set; } = "messages.inbound.dlq";

    /// <summary>Where the message worker queues one job per customer file to copy into private storage, keyed by message.</summary>
    public string MediaTopic { get; set; } = "messages.media";

    /// <summary>Media jobs that can never succeed (the message is gone, the file's position is wrong), with the reason in a header.</summary>
    public string MediaDeadLetterTopic { get; set; } = "messages.media.dlq";

    /// <summary>Where the background workers announce that a customer's file finished loading or a queued reply was sent, for the open inbox to refresh.</summary>
    public string SettledTopic { get; set; } = "messages.settled";

    /// <summary>
    /// The API's group on the settled topic. Each API instance appends its own name, so every instance reads every
    /// event: a push can only reach the browsers connected to the instance that sends it.
    /// </summary>
    public string SettledConsumerGroupId { get; set; } = "realtime-gateway-settled";

    /// <summary>The media workers' consumer group. Every worker instance shares it, so the jobs are split between them.</summary>
    public string MediaConsumerGroupId { get; set; } = "media-worker";

    /// <summary>Where the API queues a reply (today a picture or file) for the send worker, keyed by thread so one thread's replies keep their order.</summary>
    public string OutboundTopic { get; set; } = "messages.outbound";

    /// <summary>Outbound jobs that can never succeed (the message is gone, it is not a file), with the reason in a header.</summary>
    public string OutboundDeadLetterTopic { get; set; } = "messages.outbound.dlq";

    /// <summary>The send workers' consumer group. Every worker instance shares it, so the jobs are split between them.</summary>
    public string OutboundConsumerGroupId { get; set; } = "outbound-worker";

    /// <summary>The message worker's consumer group on the inbound topic.</summary>
    public string ProcessorConsumerGroupId { get; set; } = "message-processor";

    /// <summary>The API's own group for reading the persisted topic for realtime delivery; never the worker's.</summary>
    public string RealtimeConsumerGroupId { get; set; } = "realtime-gateway";

    /// <summary>
    /// Where the AI orchestrator reports what its agents did (turns, approvals,
    /// escalations), keyed by tenant, and where the API announces a changed
    /// agent configuration. Read by the API into the activity store.
    /// </summary>
    public string AgentEventsTopic { get; set; } = "agent.events";

    /// <summary>The API's group on the agent events topic; it reads from the beginning, since every event is kept.</summary>
    public string AgentEventsConsumerGroupId { get; set; } = "parrot-agent-events";

    /// <summary>Where Omni-AI publishes outbound reply requests for Parrot to send on the appropriate channel.</summary>
    public string AiReplyTopic { get; set; } = "ai.reply.requested";

    /// <summary>Events that Parrot cannot process (missing connection, invalid payload), with the reason in a header.</summary>
    public string AiReplyDeadLetterTopic { get; set; } = "ai.reply.requested.dlq";

    /// <summary>The AI reply worker's consumer group. Every worker instance shares it, so events are split between them.</summary>
    public string AiReplyConsumerGroupId { get; set; } = "parrot-ai-reply";

    /// <summary>Where Parrot publishes payment events (payment.confirmed) for Omni-AI, keyed by conversation.</summary>
    public string PaymentEventsTopic { get; set; } = "payment.events";

    /// <summary>The catalog service's row and activity events; the API reads its ItemActivity ones into the activity log.</summary>
    public string CatalogEventsTopic { get; set; } = "catalog.events";

    /// <summary>The API's own group on <see cref="CatalogEventsTopic"/>, so it reads every event whatever else reads the topic.</summary>
    public string CatalogActivityConsumerGroupId { get; set; } = "parrot-catalog-activity";

    /// <summary>Omni-AI's agent activity (refused tools, questions, hand-overs), keyed by workspace id, for the activity log.</summary>
    public string ActivityEventsTopic { get; set; } = "activity.events";

    /// <summary>The API's own group on <see cref="ActivityEventsTopic"/>.</summary>
    public string ActivityEventsConsumerGroupId { get; set; } = "parrot-agent-activity";

    /// <summary>Where Parrot publishes BusinessSourcesUpdated events, keyed by workspace id.</summary>
    public string BusinessKnowledgeSources { get; set; } = "business.knowledge.sources";

    /// <summary>The sources outbox worker's consumer group (unused — this topic is outbox-pushed, not consumed here).</summary>
    public string BusinessKnowledgeSourcesConsumerGroupId { get; set; } = "parrot-business-sources";

    /// <summary>
    /// Use Google Application Default Credentials (SASL_SSL + OAuthBearer).
    /// Required for GCP Managed Service for Apache Kafka.
    /// </summary>
    public bool UseGcpAuth { get; set; } = false;
}
