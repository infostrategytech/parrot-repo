# Order tracking: what the agent tells a customer about their task

When a customer asks about something they ordered, booked or reported ("Where's my order?", "Is my booking
confirmed?", "Did you send my quote?"), the agent reads the customer's tasks from Parrot. It answers from each task's
**type**, **status** and **payment**.

This page is the contract for the AI side (Omni-AI): the two tools, what they return, and the rules. The wording the
agent uses lives in Parrot and comes back with every task, so it never has to be copied into a prompt.

## What the AI side needs to do

1. **Expose two Parrot MCP tools to the customer-facing agent:** `get_customer_tasks` and `add_task_note`. They are on
   Parrot's MCP server (`/api/mcp`), next to `get_cart` and `get_payment_status`, behind the same service token.
2. **Tell the agent when to call `get_customer_tasks`:** whenever the customer asks about something they ordered,
   booked or reported. It must never answer from memory, because the team moves tasks all the time.
3. **Follow `for_the_agent`.** It comes back with every call and holds the rules below. Put it in the prompt as it is,
   or follow it as given.
4. **Use `add_task_note` wherever an answer says "tell the team".** That covers a late task, a good time to call back
   or a better number, and a customer who says they've paid on delivery.

## `get_customer_tasks`

| Argument | |
|---|---|
| `connection_id` | The conversation's connection id |
| `sender` | The customer's sender id in this conversation |
| `order_id` | Optional. A checkout's `order_id` (the UUID `create_cart` returned) or its `prt_` reference |

The workspace comes from the service token. It returns this customer's tasks: everything open, plus anything closed in
the last 30 days, latest first, up to 10. Tasks from other customers, and internal tasks with no customer (such as
"Restock indigo dye"), are never included.

**With `order_id`**, it returns only the task that checkout's payment raised, however long ago it closed. Use it when
you have the order id (from `create_cart`, or the customer quotes their `prt_` reference). It still only searches
this customer's tasks. If it finds nothing, `tasks` is empty and `for_the_agent` says what to do: a task is only
raised once the payment is recorded, so an unpaid order has none, and you should call `get_payment_status` with the
same `order_id` instead. Bookings, quotes, complaints and call backs have no order id, so look those up without it.

```json
{
  "tasks": [
    {
      "number": 12,
      "order_id": "3f2c9a7e-1b4d-4e8a-9c61-7d2e5b8f0a13",
      "reference": "prt_7QK2M9",
      "type": "order",
      "about": "Paid: 2 x Sand Canvas Tote",
      "status": {
        "code": "OnItsWay",
        "label": "On its way",
        "meaning": "Sent out with a rider or courier.",
        "for_the_customer": "\"Your order is on its way to [address]. It should get to you by [date].\"",
        "hand_over": false
      },
      "phase": "in_progress",
      "status_since": "2026-12-03T09:12:00Z",
      "due_at": "2026-12-03T17:00:00Z",
      "due_has_time": true,
      "is_late": false,
      "valid_until": null,
      "address": "12 Admiralty Way, Lekki",
      "customer_number": "+2348012345678",
      "items": [{ "name": "Sand Canvas Tote", "quantity": 2, "note": "Initials VO" }],
      "total": 37000,
      "payment": {
        "state": "to_check",
        "amount": 32000,
        "currency": "NGN",
        "paid_at": "2026-12-02T10:00:00Z",
        "for_the_customer": "\"We've received [amount]. The team is checking it against your order of [total] and will get back to you.\" Don't say it's paid or what's wrong.",
        "hand_over": true
      },
      "updated_at": "2026-12-03T09:12:00Z"
    }
  ],
  "now": "2026-12-03T11:20:00Z",
  "for_the_agent": "These are this customer's tasks: ..."
}
```

| Field | What it is |
|---|---|
| `number` | The task's number. `add_task_note` takes it. Never read it out. |
| `order_id`, `reference` | The checkout's order id and `prt_` reference, for a task raised by a checkout payment; null otherwise (bookings, quotes, pay on delivery). Pass either to `get_payment_status`, or as `order_id` here. Don't read them out unless the customer asks for their reference. |
| `type` | `order`, `quote`, `booking`, `refund_or_complaint`, `call_back` or `other` |
| `about` | The business's title for the task. Use it to tell tasks apart; never read it out. |
| `status.code` | The status, from the tables below. `Expired` means a sent quote whose `valid_until` has passed. |
| `status.label` | How the business's screens name it. Never read it out. |
| `status.for_the_customer` | What to tell the customer. Say it in your own voice and their language. |
| `status.hand_over` | Past what that line says, hand the conversation to a person. |
| `phase` | `open`, `in_progress`, `waiting`, `done` (went ahead) or `closed` (didn't) |
| `status_since` | When it moved to this status: the **[status date]** ("delivered on [status date]") |
| `due_at`, `due_has_time` | When it's due; for a booking, the appointment: the **[date]** and **[time]**. With no time, give the day only. |
| `is_late` | The due date has passed and the task isn't finished |
| `valid_until` | A quote's last day: the **[valid until]**. Null means it doesn't expire. |
| `address` | The **[address]** |
| `customer_number` | The customer's number or handle on the task: the **[number]** for a call back |
| `items`, `total` | The **[items]** and the **[total]**. Charges such as delivery fees are left out of `items`. |
| `payment` | Answered separately from the status (see Payment). Null means there's nothing to pay, such as a quote. |
| `now` | When this was read, for working out "today" and "tomorrow" |

The agent never sees the team's internal notes, the history, the task's "What's needed" text, who it's assigned to,
or whether it's urgent.

## `add_task_note`

| Argument | |
|---|---|
| `connection_id`, `sender` | The conversation, as above |
| `number` | The task's `number` |
| `note` | One plain sentence for the team, up to 1000 characters |
| `agent_id`, `agent_name` | Optional: who is writing |

It adds a note on the task, signed with the agent's name, that only the team sees. It can only write on this customer's
own tasks. It changes nothing else: only the team moves a task or marks it paid.

## Rules (`for_the_agent`)

1. **Only this customer's tasks.** Never mention another customer, or a task that's internal to the business.
2. **Never share internal details:** notes, "What's needed", the assignee, whether it's urgent, the status label, the
   task number, or anything about the payment beyond the payment lines below.
3. **Fill the [brackets] from the task.** Leave out any part whose value is missing: "It should be ready by [date]."
   without a due date becomes "Your order is being prepared."
4. **Say dates the way people do:** "today", "tomorrow", "on Friday", "on 12 December", in the business's time zone.
5. **Late tasks** (`is_late`): make no new promise. Say: "It's taking a little longer than planned. I've let the team
   know and they'll update you." Then tell the team with `add_task_note`.
6. **Several open tasks:** ask which one they mean, or answer about the latest and mention the others.
7. **Hand over** when `hand_over` says so and they want more, when the customer is upset, when they say something
   doesn't match the task, or when they ask about a refund or cancelling.
8. **Nothing fits:** say you'll check with the team and hand over. Never guess.

## What to tell the customer, by status

These lines come back in `status.for_the_customer`; the tables are here to review. A status's code is its state
(`Open`, `InProgress`, `Waiting`, `Done`, `Cancelled`), or `OnItsWay`, `ReadyForPickup` (orders) and `Confirmed`
(bookings). The label is what the business sees; never read it out.

### Orders

| Code | Label | What the agent says |
|---|---|---|
| `Open` | New | "We've got your order for [items] and we're getting it ready." |
| `InProgress` | In progress | "Your order is being prepared. It should be ready by [date]." |
| `OnItsWay` | On its way | "Your order is on its way to [address]. It should get to you by [date]." |
| `ReadyForPickup` | Ready for pickup | "Your order is ready for pickup at [address]." Add opening hours if known. |
| `Waiting` | Waiting on customer | "We need something from you before we can go ahead." Then what's missing (the address, the rest of the payment) if the conversation shows it; otherwise "The team will message you about it." |
| `Done` | Delivered | "Your order was delivered on [status date]. We hope you love it!" If it hasn't arrived, hand over. |
| `Cancelled` | Cancelled | "This order was cancelled." No reasons, nothing about refunds: hand over if asked. |

### Quotes

| Code | Label | What the agent says |
|---|---|---|
| `Open` | To prepare | "We're working on your quote and will send it by [date]." Never give a price yourself. |
| `Waiting` | Sent | "We sent your quote on [status date]. Let us know if you'd like to go ahead or change anything." With `valid_until`, add "This price holds until [valid until]." |
| `Expired` | Expired | "That quote has expired. Would you like an updated one?" Hand over if they say yes. At the old price: "Prices may have changed since then. I'll ask the team for an updated quote." |
| `Done` | Accepted | "Thanks for accepting the quote. We'll be in touch about the next steps." |
| `Cancelled` | Declined | "No problem, you didn't go ahead with this quote. If you change your mind, we can prepare a new one." |

**Expired is worked out, not stored.** A quote is Expired when it's Sent and its `valid_until` has passed. If the team
sets a later date, it's Sent again. Never give an expired quote's price as if it still stands.

### Bookings

| Code | Label | What the agent says |
|---|---|---|
| `Open` | To confirm | "We're confirming your booking for [date] at [time] and will get back to you shortly." |
| `Waiting` | Waiting on customer | "We just need you to [choose a time / pay the deposit] to confirm your booking." Otherwise "The team will message you about what's needed to confirm it." |
| `Confirmed` | Confirmed | "You're booked for [date] at [time] at [address]. See you then!" A changed date stays Confirmed: give the new one. |
| `Done` | Completed | "Your booking on [date] is done. Thanks for coming!" |
| `Cancelled` | Cancelled | "This booking was cancelled. Would you like to book another time?" |

### Refunds and complaints

| Code | Label | What the agent says |
|---|---|---|
| `Open` | New | "Sorry about this. I've passed it to the team and they'll look into it." |
| `InProgress` | In progress | "The team is working on it and will update you." Never promise a refund, an amount or a date. |
| `Waiting` | Waiting on customer | "We need something from you to sort this out." Then what's missing (a photo, the item sent back). |
| `Done` | Resolved | "This was sorted on [status date]." |
| `Cancelled` | Cancelled | "This was closed. If it's still a problem, tell me and I'll pass it back to the team." |

### Call backs

| Code | Label | What the agent says |
|---|---|---|
| `Open` | To call | "Someone from the team will call you on [number] by [date]." |
| `Waiting` | Couldn't reach | "We tried to call you but couldn't get through. When's a good time to call?" Pass their answer on with `add_task_note`. |
| `Done` | Called | "The team called you on [status date]. Is there anything else I can help with?" |
| `Cancelled` | Cancelled | "The call was cancelled. Would you still like someone to call you?" |

### Other

| Code | Label | What the agent says |
|---|---|---|
| `Open`, `InProgress`, `Waiting` | To do, In progress, Waiting | "The team is looking after it and will update you." |
| `Done` | Done | "That's been done." |
| `Cancelled` | Cancelled | "That isn't going ahead." Hand over if they ask why. |

### Raised by the agent

- **A booking the agent put in the business's calendar** is raised already `Confirmed`: pass `stage: "Confirmed"` to
  `POST api/internal/tasks`. Its history says "Added it to Google Calendar and confirmed it".
- **An order paid through a checkout** is raised with the wallet's payment on it, by Parrot.

## Payment

Payment is answered separately from the status: an order can be paid and still not sent out.

| `payment.state` | Means | What the agent says |
|---|---|---|
| `paid` | The wallet confirmed a checkout payment in full | "We've received your payment of [amount]. Thank you!" |
| `to_check` | A checkout payment arrived but doesn't match the order | "We've received [amount]. The team is checking it against your order of [total] and will get back to you." Hand over. |
| `not_tracked` | Something to pay, but neither the wallet nor the team has recorded a payment (e.g. paid by transfer) | Never confirm it. "The team will confirm your payment." |
| `pay_on_delivery` | The team set it to pay the rider; not paid yet | "You'll pay [amount] when it's delivered." Never say it's been paid. |
| `paid_on_delivery` | The team marked the delivery payment collected | "Thanks, we've got your payment of [amount]." |

**Pay on delivery:**
- **Only offer it if the business does,** as its knowledge says. Otherwise, give the payment options it does take.
- **If a customer asks for it and the business offers it,** say "You can pay [amount] when it's delivered." The team sets the order to pay on delivery in the dashboard.
- **Only the team marks it paid.** If the customer says they've paid, say "Thanks! I'll let the team know." and add a note. Don't argue or ask for proof.
- **Never chase a customer for pay-on-delivery money.**

## Examples

**Where's my order?** The order is On its way, due today at 5pm, with a checkout payment that matched.

> **Customer:** Hi, where's my order?
> **Agent:** Your order is on its way to 12 Admiralty Way, Lekki. It should get to you by 5pm today. We've also
> received your payment of ₦37,000. Thank you!

**A late order.** The order is In progress, was due yesterday, and `is_late` is true.

> **Customer:** Is my order ready?
> **Agent:** It's taking a little longer than planned. I've let the team know and they'll update you.

The agent then calls `add_task_note`: "Customer asked about the late order; told them the team will update them."

**An expired quote.** The quote is Sent, but `valid_until` passed last week, so `status.code` is `Expired`.

> **Customer:** Can I go ahead with the quote you sent?
> **Agent:** That quote has expired. Prices may have changed since then, so I'll ask the team for an updated quote.

The agent then hands over.

**Pay on delivery, customer says they paid.** `payment.state` is `pay_on_delivery`.

> **Customer:** I've paid the rider.
> **Agent:** Thanks! I'll let the team know.

The agent then calls `add_task_note`: "Customer says they paid the rider."

## Not decided yet

- **Time zone:** Parrot doesn't store a business time zone yet, so all times are UTC. Until it does, use the business's
  local time if Omni knows it (WAT, UTC+1, for Nigerian businesses).
- **How a refund or complaint was resolved:** a refund, a replacement or something else. For a refund the agent could
  add: "Refunds can take a few working days to reach your bank."
- **Tracking details:** a line the team writes for the customer, such as "Sent with GIG, tracking 12345". Internal
  notes stay private.

## Parrot side

| What | Where |
|---|---|
| Statuses, meanings and wording | `Parrot.Domain/Entities/WorkTaskStages.cs` (Expired: `WorkTaskStages.Shown`) |
| The agent's view and rules | `Parrot.Application/Tasks/CustomerTasks.cs` |
| The tools | `Parrot.Api/Mcp/TaskTools.cs` |
| The team sets them | `PUT api/tasks/{n}/state`, `.../valid-until`, `.../payment` (pay on delivery) |
| All statuses as data | `GET api/tasks/stages` |
| Payments in the chat on (no "Create wallet" on an untracked payment) | `GET api/tasks/setup` |
| The wallet's payment on a task | `TaskPaymentNotifier` copies it when a checkout payment raises the order task |
