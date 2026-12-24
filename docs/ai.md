# Using BlitzPdf with AI assistants

Coding assistants know libraries from their training data. A new library is not there, so an assistant guesses names
that do not exist. BlitzPdf solves this with documentation that is made for assistants:

| File | Use |
|---|---|
| [`docs/ai-reference.md`](ai-reference.md) | The rules, the API and tested examples in one file. This is the one to give to an assistant. |
| [`docs/api.md`](api.md) | Every public type and member, generated from the library. |
| [`llms.txt`](../llms.txt) | An index of the documentation with one line for each page. |
| [`schemas/blitzpdf.xsd`](../schemas/blitzpdf.xsd) | The exact grammar of the XML templates. |

All of them are also **inside the NuGet package**, so an assistant can read the files that belong to the version that
your project uses, without internet access:

<!-- snippet kind=none -->
```text
Windows        %USERPROFILE%\.nuget\packages\blitzpdf\<version>\docs\ai-reference.md
Linux, macOS   ~/.nuget/packages/blitzpdf/<version>/docs/ai-reference.md
```

## Instructions for your project

Copy `ai-reference.md` into your repository, for example as `docs/blitzpdf.md`, and add this text to the file that your
assistant reads (`AGENTS.md`, `CLAUDE.md`, `.github/copilot-instructions.md` or the rules of your editor):

<!-- snippet kind=none -->
```text
## PDF generation

PDF documents are generated with the BlitzPdf NuGet package.
- Read docs/blitzpdf.md before writing or changing PDF code. Use only the methods listed there.
- A box holds one content. Use Column or Row for several.
- Each document is a static class with a Create(model) method that returns a PdfDocument. Load data before calling it.
- Format numbers and dates with an explicit culture.
- After a change, run the document with realistic and with very long data, and check that ToArray() does not throw.
```

## Prompts that work

Say what the document is for, which data it gets and how it should look:

> Read docs/blitzpdf.md. Create `DeliveryNoteDocument.Create(DeliveryNote note)` with BlitzPdf: A4, our logo at the top
> left, sender and recipient side by side, a table with position, article number, description and quantity, and two
> signature lines that stay together. The table can have 300 rows. Page numbers in the footer.

To copy an existing layout, attach a picture or a PDF of it and ask for the same structure. To change a document, ask
for one thing at a time and look at the result.

## Checking the result

Assistants write layout code without seeing it. These checks find almost all mistakes:

1. **Compile.** An invented method does not survive this step.
2. **Generate the PDF** with normal, empty and very long data. A `LayoutException` says which element does not fit.
3. **Look at it.** `document.SaveImages(i => $"page-{i + 1}.png")` [writes the pages as pictures](export.md) that the
   assistant can look at, and the [live preview](preview.md) shows every change in the browser.

Error messages name the cause and often the solution. Give them to the assistant unchanged.
