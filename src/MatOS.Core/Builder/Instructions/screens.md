# Screens

How the pages are laid out, whatever the look:

- **Things the person keeps** (recipes, contacts, tasks) have a **list page** and a **separate page to create and edit one**. No editing
  inside the list, no editing in a popup.
- **A list page**: the title, then a **toolbar** above the list (a search field; Filter and Sort when the list has more than a handful of
  things, as small dialogs or a row of choices; the number of things), then the list as a table (a card per row on a phone), then a
  pager directly under it when there are more than 25 (the page number in `?page=`), then the actions below it, left-aligned
  ("New recipe"). The title of a row is the link that opens it. Search, filter, sort and page are kept in the address (`?q=&sort=&page=`),
  so the back button and a bookmark work.
- **An empty list** says so in a friendly sentence and offers the action that fills it ("No recipes yet. Add the first one.").
- **A form**: the label above each field, a hint below it where it helps, the error of a field right at the field and a summary of the
  errors on top. The buttons below the form, in this order: Save, Back, and apart from them, on the right, Delete (only when editing).
  Delete asks first ("Delete the recipe Pancakes? This cannot be undone.") and names the thing. Mark required fields with `*`.
  Use the right input type (`email`, `number`, `date`, `url`, `tel`) and `autocomplete`.
- **After saving**, go back to where the person came from (usually the list) and show a short message ("Recipe saved.") that disappears.
- **One main action per page** is the primary button; the others are plain. A button's text starts with a verb.
- **Status** is a small pill with a word, never colour alone.
- **On a phone** (390 px wide) every page works: one column, no sideways scrolling, buttons at least 44 px high, text fields at least
  16 px, a table becomes cards. Check every page in your mind at 390 px.
- **Accessible**: one `h1` per page, `<html lang="…">`, every field has a `<label for>`, every icon-only button an `aria-label`, a visible
  focus, everything works with the keyboard, a skip link to the content first. The title of the tab is `Page · App`.
- **Light and dark**: the app follows the system's light or dark setting.
- Dates and numbers in the person's language. Times in their time zone.
