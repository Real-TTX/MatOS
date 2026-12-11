# The icon and the colour

`icon.svg` at the top of the source is the app's logo: MatOS shows it on the home screen, in the dock and in its lists, and the app uses
the same file as its favicon and in its top bar. It follows the identity rules of MatDesign for app logos:

- A **rounded square of one flat colour** (the accent) with **one simple white glyph** in the middle that says what the app is about
  (a book for recipes, a check mark for tasks, a coin for money). No text, no letters, no gradient, no shadow, no outline around the tile,
  no second colour (white on the accent, or the dark `#0b1020` when the accent is light).
- Exactly this frame: `<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 128 128"><rect width="128" height="128" rx="28" fill="#2f855a"/> … </svg>`.
  The glyph stays inside the middle 72 × 72 (from 28 to 100), drawn with `fill="#ffffff"` shapes or `stroke="#ffffff"` lines of width 8
  to 10 with round caps and joins (`stroke-linecap="round" stroke-linejoin="round" fill="none"`). Few elements: `path`, `circle`, `rect`,
  `line`, `polyline`, `polygon`, `g`. It must read at 24 px: bold, simple, centred.
- The file is a picture and nothing else: no `<script>`, no `on…=` attribute, no `<image>`, `<a>`, `<foreignObject>`, animation, style
  with `url(…)`, or reference outside the file. MatOS refuses an icon that has one. Under 4 KB is plenty.

**The accent** (`accent` of the manifest) is the app's colour: the tile, and the accent of its look. Choose one that

- fits the app (green for food or money, warm for something friendly, calm for work),
- reads well with white on it (a contrast of at least 4.5:1: choose a deep shade, not a pale one),
- is clearly different from the registered apps of the family, which already use these: #6164ec, #8558ec, #d6336c, #a21a50, #1d78be,
  #2f6feb, #204db6, #f5b800, #a21caf, #0a7d57, #0b7f8a, #14b8a6, #475569, #268538, #d03d33, #3472d8, #8e24aa, #205a8e, #0369a1,
  #2563eb, #295cff, #6d5df6, #1b6ec2, #2d5fb8, #bf5610, #6c5ce7, #00819b, #418251, #9c3d12, #4338ca. Blues and purples are crowded: prefer
  deep teal-green, olive, brown, rust, plum or pink-red hues that are not in that list.
- never the colours of a status (pure green, amber, red or blue): those mean success, warning, error and information.

Keep the icon and the accent when you change the app, unless the person asks for a new one.
