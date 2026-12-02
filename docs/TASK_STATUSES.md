# Task statuses: what they mean, and what the agent tells the customer

Each type of task has its own statuses (an order is *In fulfillment*, a quote *Sent*, a call back *No answer*). The
agent can read them so it can answer a customer who asks for an update. This page is the contract for the AI side
(Omni-AI) and a map of the Parrot side.

The list lives in one place: `Parrot.Domain/Entities/WorkTaskStages.cs`. The API, the dashboard menus and the agent
all read it, so a status means the same everywhere. To change a word, change it there.

## The statuses

Every status sits in one of five states that every task has. The lists, tabs and counts go by the state.

| State | Means |
|---|---|
| Open | Needs the business; nobody has started |
| InProgress | Under way |
| Waiting | On the customer or someone else |
| Done | Went ahead |
| Cancelled | Closed without going ahead |

| Type | Open | InProgress | Waiting | Done | Cancelled |
|---|---|---|---|---|---|
| Order | Created | Confirmed, In fulfillment (steps: On its way, Ready for pickup) | On hold | Completed | Cancelled, Failed |
| Quote | Draft | | Sent, Under review | Accepted | Rejected, Expired, Withdrawn |
| Booking | Requested | Confirmed, In progress | | Completed | Cancelled, No show |
| Refund or complaint | Open | Under review, In progress | On hold | Resolved | Rejected, Cancelled |
| Call back | Requested | Scheduled | No answer (will try again) | Completed | Unreachable, Cancelled |
| Other | Pending | In progress | On hold, Blocked | Completed | Cancelled |

`GET api/tasks/stages` returns the whole list, with each status's code, label, state, meaning and customer wording.

A task saved before statuses had types reads as its type's first status in its state (an old Waiting call back reads
as No answer).

## The agent's tool: `get_customer_tasks`

The tool is on Parrot's MCP server (`/api/mcp`), alongside `get_cart` and `get_payment_status`. It is read only: only
the team moves a task.

| Argument | |
|---|---|
| `connection_id` | The conversation's connection id |
| `sender` | The customer's sender id in this conversation |

The workspace comes from the service token. The tool returns the customer's open tasks and those closed in the last
30 days, latest first, up to 10:

```json
{
  "tasks": [
    {
      "number": "T-12",
      "type": "order",
      "about": "Paid: 2 x Sand Canvas Tote",
      "status": {
        "code": "OnItsWay",
        "label": "On its way",
        "meaning": "Sent out with a rider or courier.",
        "for_the_customer": "\"Your order is on its way to [address].\" Add when it should arrive if the task is due then. Only give a date or time the task has; never make one up.",
        "hand_over": false
      },
      "phase": "in_progress",
      "due_at": "2026-12-03T17:00:00Z",
      "due_has_time": true,
      "address": "12 Admiralty Way, Lekki",
      "items": [{ "name": "Sand Canvas Tote", "quantity": 2, "note": "Initials VO" }],
      "total": 37000,
      "payment": {
        "state": "to_check",
        "amount": 32000,
        "currency": "NGN",
        "paid_at": "2026-12-02T10:00:00Z",
        "for_the_customer": "A payment arrived but doesn't match the order. Don't say it's paid or what's wrong: say the team is checking it and will message them."
      },
      "updated_at": "2026-12-02T11:20:00Z"
    }
  ],
  "for_the_agent": "These are this customer's tasks: ..."
}
```

- **`type`**: `order`, `quote`, `booking`, `refund_or_complaint`, `call_back` or `other`.
- **`phase`**: `open`, `in_progress`, `waiting`, `done` or `closed`. `done` went ahead; `closed` didn't.
- **`status.for_the_customer`**: what to say. Put it in your own words and the customer's language; don't paste it.
- **`status.hand_over`**: past what that line says, hand the conversation to a person.
- **`payment`**: only on a task a checkout payment raised. `paid` arrived in full; `to_check` doesn't match the order. It is kept apart from the status: a paid order can still be on hold.
- **`for_the_agent`**: the rules that hold for every status. Put it in the prompt or follow it as given.

The agent never sees the team's notes, the history, who is on the task, or the details the business wrote for itself.

### Rules for the agent

1. Call `get_customer_tasks` when the customer asks for an update. Don't answer from memory.
2. Find the task they mean by what it's about, its items or its number. Ask if more than one fits.
3. Don't read out a status label or the task number unless it helps the customer.
4. Only give a date or time the task has (`due_at`). Never make one up.
5. Never promise a refund, an amount or a reason the task doesn't give.
6. When nothing fits, say you'll check with the team and hand over.

## Raising a task at a status

`POST api/internal/tasks` takes an optional `stage`: where the task starts, if the status is one of its type's and
still open. For example, a booking the agent already put in the calendar starts as `Confirmed`. Anything else,
including a closed status, starts at the type's first status, so the task is always raised.

## Parrot side

| What | Where |
|---|---|
| The statuses, meanings, customer wording | `Parrot.Domain/Entities/WorkTaskStages.cs` |
| Stored on the task | `WorkTask.Stage` (code), `WorkTask.State` kept with it, `WorkTask.Payment` (jsonb) |
| Moving a task | `PUT api/tasks/{number}/state` with a status code (`InFulfillment`) or a state (`Done`, which moves it to the type's first status in that state) |
| The payment on the task | `TaskPaymentNotifier` copies the wallet's record when a payment raises the order task |
| The agent's view | `CustomerTasks` (Application), `TaskTools.get_customer_tasks` (Api/Mcp) |
