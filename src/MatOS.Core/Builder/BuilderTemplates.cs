namespace MatOS.Core.Builder;

/// <summary>A starting point of the page New: a description in the person's words, a stack and the switches, filled into the form (they change it as they like).</summary>
public sealed record BuilderTemplate(string Id, string Name, string Icon, string Blurb, string Description, string Stack, BuilderSwitches Switches);

/// <summary>The templates of the App Builder (docs/ARCHITECTURE.md "The App Builder", "Templates"): plain data, no code of their own; the AI writes every app from its words.</summary>
public static class BuilderTemplates
{
    private static readonly BuilderSwitches Family = new(MatUi: true, Identity: true, Ai: false, Mail: false, Notify: false, Platform: false);

    public static readonly IReadOnlyList<BuilderTemplate> All =
    [
        new("recipes", "Recipe box", "book", "Recipes with ingredients, steps and tags.",
            "A recipe box for the family: recipes with a name, ingredients (amount and item), steps, a photo link, the cooking time and tags. Search by name and tag, "
            + "a list sorted by name or by the last change, and a page \"What we cooked this week\" where we tick the recipes we made.",
            BuilderStacks.DotNet, Family),
        new("inventory", "Inventory", "box", "What is where, with amounts and a low-stock list.",
            "An inventory of the household: things with a name, a category, where they are (room and shelf), the amount and the amount at which we should buy more. "
            + "A list with search and a filter by room and category, a page to change the amount quickly (+1, −1), and a list of what is running low.",
            BuilderStacks.DotNet, Family),
        new("habits", "Habit tracker", "check-square", "Daily habits and their streaks.",
            "A habit tracker: habits with a name, how often (every day, on some weekdays, a number of times a week) and a colour. The start page shows today's habits to "
            + "tick off; each habit has a page with its calendar of the last weeks and its streak.",
            BuilderStacks.DotNet, Family),
        new("kanban", "Task board", "layers", "A board with columns and cards.",
            "A task board for a small team: boards with columns (To do, Doing, Done by default, renamable), cards with a title, a description, who does it and a due "
            + "date. Move a card to another column from its page; a list of the cards due this week; everybody signs in with their own account.",
            BuilderStacks.DotNet, Family),
        new("forms", "Form and answers", "file-text", "A public form and the list of its answers.",
            "A form for a sign-up (a name, an e-mail address, how many people, a note) on a public page that needs no sign-in, with a limit of places. The answers in a "
            + "list for the people who sign in, with the number of places left and an export as CSV.",
            BuilderStacks.DotNet, Family with { Mail = true }),
        new("links", "Link page", "link", "A page of links in groups.",
            "A start page of links: groups (Family, Work, Shopping) with links (a title, the address, a short note). Edit them on a page of their own; the start page shows "
            + "the groups as cards with a search over all links.",
            BuilderStacks.Node, BuilderSwitches.None with { MatUi = true }),
        new("dashboard", "API dashboard", "dashboard", "Numbers from a JSON API on one page.",
            "A dashboard that shows numbers from a JSON API: the address of the API and the fields to show are options of the app. It reads the API every five minutes, "
            + "shows each number as a tile with its change since yesterday, and keeps the readings of the last 30 days for a small chart per number.",
            BuilderStacks.Node, BuilderSwitches.None with { MatUi = true, Platform = true }),
        new("site", "Website", "globe", "A small website with a few pages.",
            "A small website for a club: a start page with the next dates, a page about the club, a page with photos (links to pictures) and a contact page with an "
            + "address and a map link. Calm and readable, light and dark.",
            BuilderStacks.Static, BuilderSwitches.None),
    ];

    public static BuilderTemplate? Find(string? id) => All.FirstOrDefault(t => t.Id == id);
}
