namespace Parrot.Web.Components.Pages.Dashboard.AiAgents;

// Shared by agent setup on the web and Business profile on the web and the phone (moved here 26 November 2026).

/// <summary>
/// The kind of business, for small businesses that sell and serve on their
/// chats: it shapes the first draft of the job description, the questions to
/// try it with, and what an agent there must be careful about.
/// </summary>
public sealed record AgentIndustry(string Id, string Name, string Examples, string? Careful, IReadOnlyList<string> TryWith)
{
    public static readonly IReadOnlyList<AgentIndustry> All =
    [
        new("fashion", "Fashion & clothing", "Clothes, fabrics, shoes, bags", "Never promise a delivery date you can't confirm.",
            ["Do you have it in a size 12?", "Can I see other colours?"]),
        new("beauty", "Beauty & personal care", "Salons, spas, skincare, hair", "Never promise results from a treatment or product.",
            ["Is this good for oily skin?", "How long does braiding take?"]),
        new("food", "Food & restaurants", "Restaurants, catering, bakeries", "Never say a dish is free of an allergen unless you're sure.",
            ["Does it contain nuts?", "Do you cater for events?"]),
        new("groceries", "Groceries & supermarkets", "Groceries, drinks, household items", "Never confirm an item is in stock without checking.",
            ["Do you have Golden Penny semovita?", "Do you deliver on Sundays?"]),
        new("health", "Health & pharmacy", "Clinics, labs, pharmacies", "Never give medical advice or a diagnosis.",
            ["What are your test prices?", "Do I need to fast before a blood test?"]),
        new("electronics", "Phones & electronics", "Phones, gadgets, repairs", "Never promise a warranty you don't offer.",
            ["Is this phone UK used or new?", "Do you fix cracked screens?"]),
        new("home", "Home & furniture", "Furniture, decor, appliances", "Never confirm measurements you haven't checked.",
            ["Can you make it in a different size?", "Do you assemble on delivery?"]),
        new("property", "Real estate & property", "Rentals, sales, short lets", "Never confirm a price or a viewing without checking with you.",
            ["Is the 2-bedroom in Lekki still available?", "Can I view it this weekend?"]),
        new("education", "Education & training", "Schools, tutors, courses", "Never promise a result or a certificate you don't give.",
            ["When does the next class start?", "How much are the fees?"]),
        new("travel", "Travel, hotels & events", "Hotels, tours, event venues", "Never confirm a booking until it's paid for.",
            ["Is the hall free on 20 December?", "Do you have airport pickup?"]),
        new("logistics", "Logistics & delivery", "Couriers, dispatch, haulage", "Never promise a delivery time you can't see.",
            ["How much to send a parcel to Abuja?", "Where is my package?"]),
        new("finance", "Finance & payments", "Lending, savings, payments", "Never ask for a PIN, password or OTP.",
            ["How do I apply for a loan?", "My transfer hasn't arrived"]),
        new("services", "Professional services", "Lawyers, accountants, consultants", "Never give legal or financial advice.",
            ["How much is a consultation?", "Can you register my business?"]),
        new("other", "Something else", "Any other kind of business", null,
            ["What do you do?", "How can I reach you?"]),
    ];

    public static AgentIndustry? Of(string? id) => All.FirstOrDefault(industry => industry.Id == id);
}
