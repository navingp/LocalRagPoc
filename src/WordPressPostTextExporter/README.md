# WordPress post text exporter

This utility reads a WordPress WXR/XML export and creates one UTF-8 `.txt` file per **published blog post**. Each text file starts with the post title followed by plain text extracted from `content:encoded`. It skips pages, media attachments, drafts, and other non-post entries.

## Run

Install the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0), open a terminal in this folder, and run:

```powershell
dotnet run -- "C:\Users\navin\Downloads\thinklygold.WordPress.2026-10-13 (2).xml" "C:\Users\navin\Downloads\thinklygold-posts"
```

The second argument is optional. Without it, files are written to a `blog-text-files` folder under the current directory.

Filenames include a sequence number and WordPress post ID, so they are unique even if two posts share a title.
