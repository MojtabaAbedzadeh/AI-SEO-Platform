# HTML page analysis

The isolated `AISEO.Crawler.Parsing` component converts fetched HTML into a deterministic SEO analysis model.

## Extracted signals

- Title, meta description, robots directives, document language and canonical URL.
- H1-H6 heading hierarchy and H1/H2 counts.
- Internal/external links, anchor text, rel and nofollow classification.
- Image URLs, alt text and missing/empty alt counts.
- Approximate visible word count, excluding script, style, noscript, template and SVG element text.
- Main-content word and paragraph counts, plus repeated paragraph occurrences after excluding common boilerplate elements.
- Main-content sentence count, average words per sentence and count of sentences longer than 25 whitespace-separated words.
- HTTP status when supplied by the caller.

## Usage

```csharp
var parser = new HtmlPageParser();
var analysis = parser.Parse(
    Encoding.UTF8.GetString(fetchResult.Content!),
    fetchResult.FinalUri!,
    fetchResult.StatusCode);
```

The caller is responsible for decoding bytes according to the HTTP charset before calling Parse. Word count is a heuristic, not a language-aware tokenizer. Sentence metrics include root-level text and semantic blocks such as paragraphs, headings, list items, quotations and table cells. Nested block text is counted once. Sentence boundaries are estimated from common terminal punctuation marks (including Persian question mark); block boundaries also separate text fragments. The 25-word long-sentence threshold and average are structural diagnostics, not a language-specific readability grade. Links and images are deduplicated by normalized URL, and URL fragments are removed.

This component does not crawl links, persist results, execute JavaScript, or make network requests.
