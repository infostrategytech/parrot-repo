# Payment events: `payment.events`

When a customer's payment is recorded, Parrot publishes one `payment.confirmed` event so the agent can tell the
customer, without waiting for them to ask. This page is the contract for the consumer (Omni-AI) and a map of the
Parrot side.

## The topic

| | |
|---|---|
| Topic | `payment.events` (`Kafka__PaymentEventsTopic`), 6 partitions, created by `kafka-topic-init` |
| Key | The conversation key (as on `messages.persisted`), so one customer's events stay in order. If Parrot couldn't find the conversation, the order id. |
| Consumer group | `omni-payment-events` (suggested) |
| Types | `payment.confirmed` only, for now |
| Delivery | At least once. Dedupe on `event_id`. |

## When it fires

Once per order, when the payment is recorded, whichever way that happens:

| How | `confirmed_via` |
|---|---|
| Accelerate's webhook | `webhook` |
| The business presses **Confirm payment** in the dashboard and Accelerate says it's paid | `dashboard` |
| The customer presses **I've paid** on the checkout and Accelerate says it's paid | `checkout` |

All three end in `PaymentConfirmationService.RecordAsync`. Whichever records the payment first wins; the others find
the order already paid and stop, so there is never a second event. Treat all three the same: `confirmed_via` is for
logs only.

The event is written in the same database transaction as the payment and the wallet credit, so it exists exactly
when the payment does. A worker then publishes it, usually within a couple of seconds.

## The message

```json
{
  "event_id": "5b2d9c1e-7a43-5f0e-9c21-3e8f1a6d4b70",
  "type": "payment.confirmed",
  "schema_version": 1,
  "occurred_at": "2026-12-01T14:06:07.102Z",
  "tenant_id": "c7e3b8a2-5d14-4f9b-8a6e-2b9c0d4f7e31",
  "workspace_id": "c7e3b8a2-5d14-4f9b-8a6e-2b9c0d4f7e31",
  "correlation_id": "0f6e2a91c4b84d7f0f6e2a91c4b84d7f",
  "payload": {
    "order_id": "70c1f69c-3815-40b6-ab11-2ce6b7eb6577",
    "reference": "prt_9e4b1c7a2f6d48e0b3a5c9d1e7f20a64",
    "status": "paid",
    "attention_code": null,
    "attention_reason": null,
    "confirmed_via": "webhook",
    "agent_id": "agt_sales_01",
    "conversation_key": "whatsapp:2348031234567:2348090001111",
    "connection_id": "3d8a6f2e-91c4-4b7d-a5e0-7c2f9b1d6e48",
    "platform": "whatsapp",
    "customer_ref": "2348031234567",
    "customer_first_name": "Ada",
    "currency": "NGN",
    "total": 15000.00,
    "paid": 15000.00,
    "paid_at": "2026-12-01T14:06:05Z",
    "lines": [
      { "name": "Ankara Shirt", "variant": "Large", "quantity": 2, "unit_price": 7500.00 }
    ],
    "reply_window_closes_at": "2026-12-02T13:58:41Z",
    "guidance": "The payment arrived. Thank the customer; the business will be in touch about delivery."
  }
}
```

| Field | Notes |
|---|---|
| `event_id` | Made from the order and the type, so it is the same on every retry. Dedupe on it. |
| `tenant_id`, `workspace_id` | Both the workspace, as `ownerUserId` is on `messages.persisted`. |
| `status` | `paid`, or `paid_needs_attention` (sold out, wrong amount). The same words `get_payment_status` uses. |
| `attention_code` | `null`, `out_of_stock`, `amount_mismatch` or `late`. Branch on this. |
| `attention_reason` | Written for the business ("Refund or arrange it with the customer"). **Never repeat it to the customer.** |
| `order_id` | The id `create_cart` returned and `get_payment_status` takes. |
| `agent_id` | The agent that made the cart, as it passed it; may be null. |
| `conversation_key`, `platform` | Null if Parrot couldn't find the conversation; use `connection_id` and `customer_ref` then. |
| `customer_first_name` | From the name on the order, else the channel's contact name. Null when neither looks like a name. |
| `total`, `paid`, `unit_price` | Naira, not kobo. `paid` can differ from `total` (`amount_mismatch`). |
| `reply_window_closes_at` | When the channel stops allowing a free reply: 24 hours after the customer's last message (48 on TikTok). Null if unknown. |
| `guidance` | What the agent may say, the same text `get_payment_status` gives. |

The customer's email and phone number are left out on purpose.

## What the consumer must do

1. **Dedupe on `event_id`.** A replayed event must never send a second message.
2. **Ignore old events.** Start a new consumer group at `latest`, and skip any event whose `occurred_at` is more than
   about 30 minutes old, so a backlog never messages customers about yesterday's payments.
3. **Respect the reply window.** Past `reply_window_closes_at`, send nothing. WhatsApp would need an approved template.
   The business still gets its Order task either way.
4. **Wait if the conversation is busy.** The event can arrive mid-turn: retry on the conversation lock, don't drop it.
5. **Don't repeat yourself.** If the agent already confirmed this `order_id` in the conversation through
   `get_payment_status`, skip it.
6. **Reply the usual way,** through `ai.reply.requested`.
7. **Skip what you don't know.** An unknown `type` or `schema_version` is skipped, not failed on.

## What the customer should get

Short, in the agent's voice and the conversation's language. Amounts as `₦15,000` (use `paid`). At most three
items, then "and N more". First name if there is one, never "Dear customer". No references or ids.

| `attention_code` | Must say | Must not | Example |
|---|---|---|---|
| `null` | Received, the amount, the team will be in touch about delivery | Promise a delivery date | Thanks, Ada! We've received your payment of ₦15,000 for 2 × Ankara Shirt (Large). The team will be in touch shortly about delivery. 🙏 |
| `out_of_stock` | Received; an item sold out; the team will contact them | Promise a refund or delivery | Thanks, Tunde, we've received your payment of ₦27,500. Unfortunately one of your items sold out just before it came through. The team will contact you shortly to sort it out. |
| `amount_mismatch` | Received ₦X; it doesn't match; the team will check | Say who got it wrong | Thanks, Ada, we've received a payment of ₦12,000 for your order. The amount doesn't quite match the order total, so the team will check it and get back to you shortly. |
| `late` | Received; it came after the checkout closed; the team will confirm | Promise the items are still held | Thanks, Ada, we've received your payment of ₦15,000. It came in after the checkout had closed, so the team will confirm your order and get back to you shortly. |

## Checks for the consumer

- A `paid` event sends one message with the right amount.
- The same event again sends nothing.
- A `paid_needs_attention` event never contains "refund" or a delivery promise.
- An event older than 30 minutes, or past `reply_window_closes_at`, sends nothing.
- If the agent already confirmed the payment in the conversation, nothing is sent.

## Parrot side

| File | What |
|---|---|
| `Parrot.Application/Payments/PaymentEvents.cs` | The message, `attention_code`, the event id, the outbox row |
| `Parrot.Application/Payments/PaymentStatusWords.cs` | Status words and guidance shared with `get_payment_status` |
| `Parrot.Application/Payments/PaymentConfirmationService.cs` | `RecordAsync` builds the event and records it with the payment |
| `Parrot.Infrastructure/Payments/EfPaymentOrderRepository.cs` | `TryRecordPaymentAsync`: order, wallet credit and event in one transaction |
| `Parrot.Infrastructure/Payments/MongoPaymentConversationLookup.cs` | Conversation key, platform, contact name and last customer message for an order |
| `Parrot.Infrastructure/Payments/PaymentEventRelay.cs` | Claims due rows by lease, publishes, marks or backs off |
| `MessageProcessor/PaymentEventsOutboxWorker.cs` | Runs the relay (worker role `paymentevents`, on the messages service) |
| `PaymentEventOutbox` table | One row per event; `LastError` and `AttemptCount` say why one hasn't gone |

If Omni hears nothing: the worker logs `payment_events.topic_missing` at start if the topic doesn't exist, and
`payment_events.outbox_backlog` with how many events are waiting or failing.
