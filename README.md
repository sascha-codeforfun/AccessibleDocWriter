# AccessibleDocWriter

Writes short documents as docx and as PDF that meets PDF/UA and PDF/A.

The app calls itself Accessible Document Writer. It is a small editor for the one-to-three-page document: headings, paragraphs, lists, definition lists,
links, footnotes, pictures, simple tables. It has nothing else, on purpose. What it cannot do, it cannot get wrong: there is
no way to fake a heading with bold text, type a dash for a bullet, or insert a picture without
saying what it shows. From such a document it writes

- a **.docx** that Word and LibreOffice open as what it is (real heading styles, real lists,
  alternative texts, language marks, title and language in the properties), and
- a **PDF** that is **PDF/UA-1** and **PDF/A-2a** at once, written directly: every piece of text is
  tagged or an artifact, a page break is a layout decision and never an empty tag, and the file
  carries both conformance marks.

It is not for long documents with chapters, tables with merged cells or cross-references. Other programs
are better at those and should be used for them.

## Before you build or run it

- **Reads or sends personal data:** reads the clipboard when you paste into the text: its plain
  text, or, when it holds no text, a picture (a copied picture or screenshot, or a picture file
  copied in Explorer). Nothing is sent anywhere.

## Where it writes

The files you save or export, and `AccessibleDocWriter.json` next to the exe (the stored style
sheets, the defaults of a new document, how the page is coloured on screen, and whether other picture formats are accepted). One more thing, and only when you choose "Add to
dictionary" on an underlined word: that word goes into your own word list in Windows (kept by
Windows in your profile, under `AppData\Roaming\Microsoft\Spelling`), where other programs that
use Windows' spell checking find it too. Nothing else in AppData, the registry or the user profile.
It has no network access of its own.

## Requirements

- **To run:** Windows 10 or 11, 64-bit. Nothing to install: the program is one self-contained file
  with the .NET runtime inside.
- **To build:** the .NET 10 SDK. No NuGet packages.

## Build

```
dotnet publish AccessibleDocWriter/AccessibleDocWriter.csproj -c Release
```

This writes the single `AccessibleDocWriter.exe` to
`AccessibleDocWriter/bin/Release/net10.0-windows/win-x64/publish/`. The exe carries its runtime, so
runtime security updates arrive only with a new build.

## Tests

```
dotnet run --project AccessibleDocWriter.Tests
```

The tests cover the logic in `AccessibleDocWriter.Core` and run on any OS. The runner is
self-written, so the test project needs no packages either.

```
dotnet run --project AccessibleDocWriter.Tests -- --samples C:\Temp\adw
```

writes `sample.pdf` and `sample.docx` with one of everything, to put through PAC, veraPDF or Word.

## What a document can hold

| In the app | In the .docx | In the PDF |
| --- | --- | --- |
| Heading 1 to 6 | the built-in styles `heading 1` … `heading 6` with their outline levels | `H1` … `H6`, and a bookmark each |
| Paragraph | `Normal` | `P` |
| Bulleted and numbered list, three levels | real numbering; every list starts at 1 | `L` › `LI` › `Lbl` + `LBody`, nested in the item's body, with the kind of numbering |
| Term and definition | the paragraph styles `Definition Term` and `Definition` | a list whose label is the term and whose body is the definition |
| Strong, emphasis | bold, italic | bold, italic (the family's own faces; imitated where it has none) |
| Link (web or e-mail) | hyperlink with its description as tooltip | `Link` with its annotation, a description and an underline |
| Language mark on a phrase | the run's language | `Span` with `Lang` |
| Footnote (with strong, emphasis, links, language marks) | a real footnote, in the styles `footnote text` and `footnote reference` | `Reference` › `Link` for the number, which jumps to the note; `Note` with an identifier of its own and its number as `Lbl`, the next element after the paragraph or heading that refers to it, marked as a block |
| Simple table: a header row, optionally a header column, up to ten columns, text in the cells | a real table, its first row marked as the header row that repeats; cells in the styles `Table Header` and `Table Cell`, with their shading | `Table` › `TR` › `TH` (with its scope: column, row or both) and `TD`; colours and lines are artifacts |
| Table caption | a paragraph in the style `caption`, above the table and kept with it | `Caption`, the table's first child |
| Picture with alternative text | in line, `descr` | `Figure` with `Alt` and its box |
| Decorative picture | in line, marked decorative | artifact |
| SVG picture | the PNG drawn from it; the SVG beside it | outlines (a blurred part as a picture) |
| Header pictures (left, centre, right) | header, with alternative text | artifact on every page |
| Footer (title, page number) | footer with PAGE and NUMPAGES fields | artifact on every page |
| Title, language, description, author, keywords | core properties; the language is also the default of all text | information dictionary and XMP; `Lang`; the title is shown in the window's title bar |

The **style sheet** says how each of these looks: font, size, weight, colour, spacing, the marks of
the list levels, the page and its margins. It is set up once, stored under a name, and reused. A
document's style sheet is saved in its .docx as the file's own Word styles, numbering and page
setup, so the look travels with the file and a change made to those styles in Word comes back.

## Keys

| Key | Does |
| --- | --- |
| Alt+1 … Alt+6 | makes the block at the cursor a heading of that level |
| Alt+0 | makes it a paragraph again |
| Tab, Shift+Tab | in a list: one level down (under the item above), one level up; with several items selected, all of them |
| Tab, Shift+Tab | in a table: the next cell, the cell before; Tab in the last cell adds a row |
| Enter | in a table: the cell below; from the last row, out of the table to the text after it |
| Backspace on a footnote's number | removes the footnote |
| Ctrl+V | pastes plain text; with no text on the clipboard, a picture |
| Ctrl+F | finds words on the page: all matches highlighted; Enter or F3 next, Shift+Enter or Shift+F3 previous, Esc closes |
| Ctrl+mouse wheel, Ctrl+plus, Ctrl+minus, Ctrl+0 | zoom of the page in and out, and back to 100 % |
| Ctrl+Shift+F, Ctrl+Shift+P, Ctrl+Shift+T | footnote; picture; table |
| Alt and a letter | presses a button of the toolbar or the format bar; each button's tooltip names its letter (Alt+N new, Alt+O open, Alt+S save, Alt+A save as, Alt+E export, Alt+T strong, Alt+M emphasis, Alt+L link, Alt+G language, Alt+F footnote, Alt+P picture, Alt+B table, Alt+U and Alt+D list level up and down) |
| F6, Shift+F6 | goes round the parts of the window: buttons, text, side panel, and the find bar while it is open |
| Ctrl+Tab, Ctrl+Shift+Tab | leaves the text for the next or the previous control, also from inside a list, where Tab itself changes the level |
| F7 | shows the Check tab |
| Alt+Down, Alt+Up | from the text: to the next, the previous heading |
| Right click on an underlined word | what the spell checker suggests, Ignore, Add to dictionary, Mark as another language |
| Ctrl+B, Ctrl+I | strong, emphasis |
| Ctrl+K, Ctrl+L | link, language mark |
| Ctrl+N, Ctrl+O, Ctrl+S, Ctrl+Shift+S, Ctrl+E | new, open, save, save as, export PDF |

## What is checked before export

The export refuses a document that has something left to fix; the pill in the header counts what
is left, and the Check tab lists it with a click to its place.

- no title, no valid language
- a picture with neither an alternative text nor the decorative mark
- a heading level left out (heading 3 after heading 1), a first heading that is not level 1, an
  empty heading
- a definition without a term, a term without a definition
- a link without a valid address, a language mark that is not a language tag (in the text and in
  footnotes), an empty footnote
- a header cell of a table without text (the corner where header row and header column meet may
  stay empty)
- a style colour below the WCAG contrast on white (4.5:1; 3:1 for large text); for a table's
  text and for links in a table, the contrast on the colour behind the cells

A table without a caption, and a table of one row or one column, get a hint and do not stop the
export.
- a font that is not installed, or may not be embedded
- a character no installed font can draw (found during export)

## Opening Word files from elsewhere

A .docx this app did not write is **salvaged**, not edited: the original is never changed, and the
result has to be saved under a name of its own. Before it opens, the app shows what was taken
over, what was changed on the way and what was left behind.

- **Taken over:** headings (by style or outline level), paragraphs, lists up to three levels, bold
  and italic, links, language marks, footnotes, pictures with their alternative text, simple
  tables, and the document's properties. A table is simple when it has at most ten columns, the
  same number of cells in every row, no merged cells, no table inside and nothing but text in
  its cells. Its first row becomes the header row, and a paragraph in the Caption style right
  above it becomes its caption.
- **Changed:** every other table is flattened to paragraphs, row by row; several paragraphs in
  a table's cell become one text; pictures that floated or stood in
  a line of text get a line of their own; tracked changes are taken as accepted; endnotes become
  footnotes; a footnote of several paragraphs becomes one.
- **Left behind:** text boxes, headers and footers, comments, fields, columns, page
  breaks, empty paragraphs, and all direct formatting (fonts, colours, alignment).
- **Offered, never applied silently:** short bold lines that look like headings, and lines that
  start with a typed dash or number.

Before any of that, the file goes through a narrow gate: old binary and password-protected files,
macro-enabled files, archives with duplicate or escaping part names and archives that unpack to
far more than a short document are turned away, and XML is read with DTDs prohibited and refused
when its elements are nested more than 256 levels deep. Whatever else goes wrong while a file is
read, the file is not opened and the app goes on. This is a gate for this app's narrow reading,
not a malware scanner.

## What a file from elsewhere can and cannot do

The app was gone through once with only this question in mind (November 2026, before release 1.1.0),
by reading everything that touches outside input and by running files built to break it.

- **By design:** the app connects to nothing, starts no program, runs nothing a file contains
  (no macros, scripts or fields), follows no link out of a file, and writes only where a save
  dialog was answered and into its settings file. Links are written as http, https or mailto
  and nothing else. Nothing about the machine or its user goes into a .docx or PDF but what
  was typed into the document's properties.
- **Held when tried:** part names that climb out of the package, duplicate parts, document type
  definitions and entities, pictures linked from outside, a forged mark of the app's own files
  with wild style values, a tampered settings file, and text built to break out of the PDF's
  strings and metadata.
- **Found and closed,** each with a test made from the file that showed it:
  a .docx or SVG nested tens of thousands of levels deep (it ended the program); a PNG whose
  few bytes unpack to gigabytes; any unforeseen failure while opening a file (it ended the
  program instead of saying the file was not opened); an SVG with thousands of faded or blurred
  parts (it held the app for minutes); an SVG with a size no picture has.
- **Narrowed, not closed:** two findings whose full cure cost more than they
  were worth for a file of one's own, and which are therefore cured in full only for a .docx
  Windows marks as downloaded. (1) Pictures of any kind were handed to every picture codec
  installed. That is no more than Windows itself does when Explorer draws a thumbnail, but
  pictures inside a .docx are never seen as files; formats beyond PNG, JPEG and GIF are now
  off until switched on, and stay off for a downloaded file. (2) A .docx can pair an SVG with
  a different picture, so the page shows one thing and the PDF another; for a downloaded file
  the picture is drawn anew from the SVG. **For an unmarked file this stays open**: it needs a
  crafted file that reached the computer without Windows' mark.
- **Not looked at:** the font reader was not given hostile fonts (fonts come from Windows' own
  font folders, where someone has to install them); the HueTheme kit; and the WPF side was
  read, not run under attack. This was one careful pass by those who wrote the app, not an audit by
  someone else.

## The app's own accessibility

The app is built to be used by keyboard and with a screen reader, and it has **not been tested
with one**: what follows is what the code does, not what Narrator or NVDA were heard to say.

- **By keyboard:** every command is a button with its name on it, and has a key (see Keys).
  Tab moves through the window; in a list it changes the level, and Ctrl+Tab or F6 leaves
  the text from anywhere.
- **Names:** buttons, fields, the page and the zoom carry a name for a screen reader. A picture
  on the page is named by its alternative text ("Picture: …", "Decorative picture", "Picture
  without alternative text"), a footnote's number by its note ("Footnote 2: …").
- **Said, not only shown:** a change of the status line, of what is left to fix, a notice such
  as "Lists go three levels deep", and the find count are announced politely, without moving
  the cursor.
- **Not by colour alone:** unsaved changes, things to fix, marked languages and find matches
  each have words or a shape beside their colour.
- **Contrast themes:** the interface follows a Windows contrast theme. For the page that is a
  setting ("Page colours on screen"), because the page shows the document's own colours: as the
  document whatever Windows is set to (the default), Windows' colours while a contrast theme
  is on, or Windows' colours always (without a contrast theme those are plain black on
  white). Only the screen changes; the files keep the style sheet's colours.
- **From heading to heading:** the text box cannot tell a screen reader which paragraphs are
  headings, so a screen reader's own heading keys do not work on the page. In their place:
  the Outline tab lists the headings as a tree, as a PDF viewer lists bookmarks (they are the
  PDF's bookmarks), and Alt+Down and Alt+Up go to the next and the previous heading and say
  which it is.
- **What is drawn over the page for the eye** (the previews of header, footer and footnotes,
  the page labels, the language tags, the find highlights) is passed by a screen reader. All
  of it is said elsewhere: a footnote at its number, the page count in the status bar.
- **Size:** the interface follows Windows' display scale (Settings › System › Display ›
  Scale) and can be enlarged with Magnifier (Win+Plus). It does not follow the separate
  "Text size" setting, and has no size setting of its own: scaling every window from inside
  the app is much that can break for something Windows already does. The zoom enlarges the page.

## The mark in the app's own files

Every .docx the app saves carries three custom document properties. Word shows them under
File › Info › Properties › Advanced Properties › Custom.

| Property | Value | What it is for |
| --- | --- | --- |
| `AccessibleDocWriter` | `1` | says that this app wrote the file |
| `AccessibleDocWriter.Footer` | `title`, `pages`, both, or `none` | which parts of the footer are switched on |
| `AccessibleDocWriter.Table` | for example `E3EAF2 FFFFFF 6 10` | the style sheet's colours behind header cells and behind the other cells, and the space above and below a table in points: Word's paragraph styles have no place for them |

- **Why it exists:** the app treats two kinds of file differently, and this is how it tells
  them apart. A file it wrote holds only what the app can hold, so it is opened for editing
  and saved in place, with its style sheet, header pictures and footer settings read back
  from it. Any other file is salvaged: read as far as the app can hold it, with an account of
  what was changed and dropped, into a document that has to be saved under a name of its own.
- **What it is not:** a protection, a signature or a proof of anything. Anyone can add the
  property to a file or take it away. It is there so the app, and whoever reads this, can
  understand what kind of file is at hand.
- **Without the mark** a file is simply treated as one from elsewhere and gets the salvage
  account. Nothing breaks.
- **After a change in another program** the mark is still there, because Word keeps custom
  properties. So the mark alone is not taken as a promise: the app accounts for every file it
  opens, its own included. An own file in which nothing would be changed or dropped opens as
  ever. One that now holds something the app cannot (a table with merged cells, a text box) is shown with the
  same account as a file from elsewhere, and is not overwritten.
- **The name** of the property is the app's project name and stays as it is, although the app
  is called Accessible Document Writer on screen: a file saved by any version is known.

Beside a picture made from an SVG, the file also carries that SVG under the picture's name,
tied to the document by a relationship of the app's own type
(`urn:accessibledocwriter:relationships:svg-source`). It is the same idea: other programs pass
it by, and this app finds its SVG again.

## Limits worth knowing

- **Fonts:** only fonts installed as a single `.ttf` or `.otf` file whose licence bits allow
  embedding are offered. Font collections (`.ttc`) are not read.
- **Typography:** left-aligned text, no hyphenation, no kerning, no ligatures: every character is
  its own glyph, and the PDF's text layer returns exactly the characters typed. The space a line
  is broken at is kept in the text, without width, so the tagged text reads "2025 kommen" and
  not "2025kommen" where a line ends.
- **Pictures:** the app takes PNG, JPEG, GIF and SVG. PNG and JPEG are stored as they are; a
  GIF, and a JPEG or PNG the app cannot hold as it is (CMYK, say), is converted to PNG by
  Windows' decoder for that kind. A file is known by its first bytes, not its name. Every
  other format (BMP, TIFF, WebP, HEIF, camera formats) is refused to begin with, with a message
  that names the format and says where this is changed: **Settings › Accept other picture
  formats**. With that on, any picture the codecs installed on the computer can read is
  converted to PNG. It is off at first for two reasons: such a picture is read by whatever
  codecs are installed, including ones from other makers, and a faulty codec can be attacked
  with a picture built for it; and BMP and TIFF files are large and slow to convert. It is a
  choice for someone who knows where their pictures come from.
- **Downloaded files:** Windows notes on a file that it came from outside (browsers, mail
  programs and unpackers write this "mark of the web"; a file's Properties show it as
  "Unblock"). The app reads that note when a .docx is opened, and never sets, changes or
  removes it. A marked .docx is read strictly: only PNG, JPEG and GIF pictures are taken from
  it, whatever the setting says, and a picture stored with its SVG is drawn anew from the SVG,
  which takes a moment. The account of the import says so, or the status bar when the file is
  one of the app's own. An unmarked file is spared both. A file the app saves is a new file
  and carries no mark. The mark is Windows' knowledge, not a proof: it is lost on a USB stick
  formatted FAT or exFAT, by some unpackers and on most network shares, and anyone may unblock
  a file. A file without it is not known to be safe, only not known to be from outside.
- **SVG:** a file up to 4 MB and 20,000 elements, with sides between 0.01 and 100,000 units,
  neither more than a thousand times the other, and at most 200 parts that are faded, clipped
  or blurred as a whole (24 of them blurred). A logo or pictogram is far inside all of these.
- **Tables** are simple on purpose. Merged cells, tables inside tables and tables used to place
  things side by side are what makes a table unreadable for a screen reader, so the app has no
  way to make them. A table has one header row, always the first, and optionally a header
  column; every row has the same number of cells, at most ten; a cell holds one text with
  strong, emphasis, links and language marks, and no list, picture or footnote. The columns'
  widths are worked out, in one of three ways chosen per table: fitted to the content across
  the full width (what is left over is shared out evenly), fitted to the content and only as
  wide as needed, or all the same. When the content wants more than the text's width, the
  narrow columns keep theirs and the widest wrap. A column's text is set left, centred or
  right (numbers), its header cell with it. The look comes from the style sheet: the styles
  "Table header", "Table cell" and "Table caption", and a colour behind header cells and one
  behind the other cells; there is no colouring cell by cell. The space before and after
  "Table cell" is the space above and below the whole table. A table that fits on a page is
  never split; a longer one breaks between rows, and its header row is drawn again at the top
  of the next page, as decoration: it is read once. On screen such a break is a dashed line,
  and the repeated header row is seen in the PDF only. The page shows the columns as wide as
  the PDF will have them a moment after typing, not while typing. Everything about a table
  but its cells' text is changed with the Table button: caption, header column, widths, the
  cursor's column, a row or a column more or less. In the .docx the columns carry a guess of
  their widths from the length of their text; Word fits them itself, so there they can differ
  a little from the PDF. A table has no space of its own in Word, so the space the style sheet
  gives it is written onto the paragraph above and the paragraph below it.
  An empty paragraph stands before a table that begins the text and after one that ends it, on
  screen and (after the table) in the .docx: the cursor needs a place there, and Word needs the
  paragraph. It is nothing in the PDF.
- **Footnotes** are numbered 1, 2, 3 through the document and stand at the bottom of the page
  their number is on, under a short line, in the Footnote style. A block and its footnotes stay
  together: when both do not fit on what is left of a page, both go to the next. A note is one
  paragraph and never runs on to a following page. It is written in a dialog (the Footnote
  button, with the cursor after the word it explains; the same button edits or removes the note
  whose number the cursor stands at) and shown on the sheet as a read-only preview. In the PDF
  a note is read right after the block that refers to it, though it is drawn at the bottom of
  the page, and its number in the text is a link that jumps to it. Cutting
  and pasting text takes plain text only, so a footnote does not travel with text moved that way.
- **An alternative text has no language of its own.** In both file formats it is one plain
  string, without a way to mark a phrase in it, so it counts as written in the document's
  language. What people say in a picture, or a phrase in another language, belongs in the text
  under the picture, where it can be marked; the alternative text says briefly what is shown.
- **The same picture twice** (in the header and in the text, or the same file chosen twice) is
  stored once in the .docx and once in the PDF: pictures are told apart by what is in the file.
- **Pasting a picture** goes through the same dialog as inserting one: it is not in the text
  before it is described or marked decorative.
- **SVG pictures** (in the text and in the header) are read by the app itself, without a library.
  It reads what logos and pictograms are made of: paths, rectangles, circles, ellipses, lines,
  polylines and polygons, in groups, with fill, stroke, opacity and transforms; linear and
  radial gradients; clip paths; and a plain blur (a glow).
  - **In the PDF** the SVG is drawn as outlines, sharp at any size: gradients as PDF shadings,
    a faded group as a transparency group. Only a blurred part has no outline to keep; it alone
    is a small picture with transparency, placed among the outlines.
  - **In the .docx** the picture is a PNG drawn from the SVG (1024 pixels on its longer side),
    so it looks the same in every program; the SVG travels beside it for this app to find
    again. Word and LibreOffice each draw SVG their own way, and LibreOffice drew this app's own
    logo without its glow and with lines missing, so the SVG is not what a document shows.
  - **Refused, with the reason:** text not converted to outlines, style sheets (`<style>`;
    export with presentation attributes instead), `use`, masks, patterns, embedded images,
    dashed lines, gradients that fade to transparent or repeat, filters other than a blur,
    animation. A picture with parts left out would look complete and be wrong, so the app
    draws all of an SVG or none of it.
  - A colour the SVG leaves open (`currentColor`) is black. An SVG's own size is its view box
    read as pixels at 96 to the inch. Nothing outside the file is ever read.
- **Pages:** a block (a paragraph, a list item, a term, a definition) is never split across two
  pages. One that does not fit on what is left of a page goes to the next page whole, and a
  heading goes with the block after it. That leaves a page a little emptier at times; in
  return the pagination is simple to foresee, and the same in the editor, the PDF and its
  print. Only a block taller than a whole page is broken. A break cannot be forced by hand.
- **The page on screen** is shown as the sheets the PDF will have: each as tall as the paper
  (A4 or Letter), with a gap between them and the page count in the status bar. The sheets come
  from the same layout that writes the PDF, and the page sets text as the PDF does (no kerning,
  no ligatures), so what fits on a sheet fits on the page. Should the screen ever need a line
  more than the PDF, that sheet is shown a little longer so no text is hidden.
- **Header and footer on screen** are a read-only preview: each sheet shows the header's pictures
  and the footer's line where the PDF has them, a little fainter than the text. They cannot be
  clicked into or typed in; they are changed in the Document tab.
  The page is a mild off-white on screen only; the files have a white page.
- **Spell checking** is Windows' own: the app brings no dictionary and checks the languages
  Windows has proofing tools for, each text in its language (the document's, or a marked
  phrase's). A language Windows has no tools for is not checked. Adding a word uses the
  spell checking service that is part of Windows; "Ignore" stores nothing.
- **Finding** (Ctrl+F) looks in the text on the page, upper and lower case alike, and replaces
  nothing. With "Hidden texts" ticked it also looks in what is not on the page: footnotes,
  alternative texts, link descriptions, and the document's title, description and keywords.
  Such a match selects what its text belongs to (the picture, the link, the footnote's number)
  and says where the text is; "Open" opens its dialog.
- **The spelling list** (Check tab, "Check spelling") gathers the words Windows' spell checking
  does not know from the page and from those hidden texts, each shown among the words around
  it, with a click to its place or its dialog and a right click to ignore it or add it to
  the dictionary. It is advice and never stops an export. The fields for alternative texts,
  link descriptions and the document's title, description and keywords are underlined while
  typing as well. The hidden texts are put to the spelling service that is part of Windows;
  for a language Windows has no proofing tools for, the list says that it was not checked.
- **Language marks on screen:** a marked phrase has a light orange ground, an orange line under
  it and a small tag with its language ("en") at its start, on the page and in a footnote's
  dialog. None of that is in the files: there the phrase carries its language and nothing else.
- **Header pictures** are page furniture in the PDF, as PDF/UA asks, so a screen reader skips
  them. A logo that carries a name should also be named in the title or the text.

## How far it has been verified

- The core library is built and its tests pass on Linux and are written to pass on Windows.
- The sample PDF passes qpdf's syntax check, poppler reads its tag tree as intended, and a
  self-written checker for the mechanically testable PDF/UA-1 and PDF/A-2a rules finds nothing.
- **Both marks every PDF carries have been checked from outside,** on a six-page document
  written in the app on Windows that holds everything it can write: headings to the sixth
  level, nested lists, definitions, links, language marks, footnotes (one in a list item), SVG
  and PNG pictures, a decorative picture, and three tables with caption, header row and header
  column, a link and a language mark in cells. The export of the build released as 1.1.0:
  - **PAC 2026** passes it for PDF/UA, WCAG and Quality, with no warnings.
  - **veraPDF 1.30.4** passes it for **PDF/A-2a** (153 rules, 33,541 checks, none failed) and
    for **PDF/UA-1** (106 rules, 16,372 checks, none failed).
  - A second PDF/A validator (pdfforge's online one) accepts it as valid PDF/A-2a.

  That is one document, though a full one. A document of your own is checked by the same
  code, and worth one run through PAC or veraPDF where the mark matters.
- On the way there, PAC gave two warnings on an earlier build about a footnote's tags (the
  note inside its paragraph, no link from the number) and then asked for the note beside its
  paragraph to be marked as a block. All three are as PAC wants them since build 1.0.12.
- **SVG drawing** was compared pixel by pixel with librsvg, for this app's own logo and for
  test drawings: the app's own pixels, and the PDF as poppler renders it, both agree with it
  but for the edges' smoothing. Firefox shows that PDF with its SVG outlines, its bookmarks
  nested by heading level, and its title, description and keywords.
- **Tables:** the sample's table and a 70-row table over three pages pass the same checks;
  poppler reads `Table`, `Caption`, `TR`, `TH` with scope and `TD` as intended, and LibreOffice
  shows the .docx table with header row, shading and alignment. PAC passed the three tables
  named above. An empty cell is written as an empty `TD`; no table with one has been through
  PAC, so whether it remarks on that is not known.
- The sample .docx opens in LibreOffice and python-docx with the intended styles, lists, header
  and footer. WordPad, which reads .docx with Microsoft's own parser, opens it with its tables,
  header rows, shading, alignment and links (and shows numbered lists as bullets, pictures too
  large and no header: its own limits). It has not been opened in Word; that Word passes by
  the SVG stored beside a picture is expected, not tested.
- **Adding a word to Windows' word list, and checking the hidden texts,** call a Windows service that could not be run where
  the app is written; it is tried on Windows only.
- **Reading Windows' mark on a downloaded file, and the picture conversion with its setting,**
  are Windows-only and could not be run where the app is written.
- **The WPF app is written without being compiled** where it is written: that sandbox has no
  Windows desktop reference pack. It is compiled and run on Windows afterwards.

## Layout

```
AccessibleDocWriter.slnx
AccessibleDocWriter.Core/        the logic: no WPF, no Windows-only APIs
  Model/                         document, blocks, style sheet
  Checks/                        what has to be fixed before export; link addresses
  Fonts/                         reading font files, finding faces, subsetting
  Images/                        PNG decoding and writing, JPEG measuring
  Svg/                           SVG: reading, outlines, drawing into pixels
  Layout/                        lines, pages, and which structure element each piece belongs to
  Pdf/                           the tagged PDF writer, XMP, the sRGB profile
  Docx/                          writer, reader with the import report, the package gate
  Xml/                           reading XML from outside: no DTDs, no bottomless nesting
  Export/                        check, lay out, write
  Settings/                      the settings file
AccessibleDocWriter/             the WPF front end
  Editor/                        the page: model to flow document and back, the page's colours
  Dialogs/                       link, language, footnote, picture, table, colour picker, settings, the import account
  Icons/                         the app's own icons, as vector paths on the kit's grid
  Theme/                         the HueTheme kit (1.1.5, Green), unchanged
AccessibleDocWriter.Tests/       the self-written test runner and the tests
icon/                            the icon set as supplied
```

Parts of `Core/Pdf` and `Core/Fonts` come from CrawlerSuite's document writer (the PDF syntax,
font data and font file readers); the PNG idea follows AppConsistency's ImageKit, the package
reading SpreadsheetQuery's, and the test runner is SpreadsheetQuery's. The SVG reader grew out of
CrawlerSuite's SimpleSvg.

## Theme

The app uses the HueTheme kit unchanged: Green family, no menu, one primary button (Export PDF),
kit dialogs. Two things sit outside the kit and are marked where they are:

- **The page's colours** (`Editor/Paper.cs`): the off-white page, the ink, the tint behind a
  language mark and the frame around an undescribed picture. Paper is not the screen, as in
  RepoLegibility's report palette. Text colours on the page are the document's own.
- **The page itself** is a `RichTextBox`, for which the kit has no style; it is used with the
  page's colours and no border.

- **The app's own icons** (`Icons/AppIcons.xaml`): fourteen shapes the kit does not have (save,
  strong, emphasis, language, picture, list levels, the kinds of block). They are vector paths
  on the kit's grid (16 × 16, stroke 1.6, round caps, no fills), drawn by the kit's `Hue.Icon`
  style, each marked `APP AccessibleDocWriter: added`, so they can be fed back into the kit.
  No image files.
- **The colour swatch button** (`App.Swatch` in `App.xaml`) and the colour picker
  (`Dialogs/ColorPickerWindow`), both taken over from QrCodeGenerator. The picker's palette
  holds only the presets that pass the contrast check on white.

The kit's own files are unchanged. The busy overlay is not used: nothing the app does takes
noticeable time.

## Licence

MIT, see `LICENSE.txt`.
