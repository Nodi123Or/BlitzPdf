# Performance

- [Results](#results)
- [What is measured](#what-is-measured)
- [Memory](#memory)
- [File size](#file-size)
- [How large documents are generated](#how-large-documents-are-generated)
- [Advice](#advice)
- [Run the benchmarks yourself](#run-the-benchmarks-yourself)

## Results

Median time to generate one document, from the data to the finished PDF:

| Pages | Text and table | + chart | + photo | + chart and photo |
|---:|---:|---:|---:|---:|
| 1 | 0.26 ms | 0.38 ms | 0.30 ms | 0.37 ms |
| 50 | 8.3 ms | 11 ms | 12 ms | 15 ms |
| 100 | 16 ms | 23 ms | 20 ms | 26 ms |
| 200 | 36 ms | 48 ms | 39 ms | 61 ms |
| 500 | 105 ms | 154 ms | 107 ms | 142 ms |
| 1,000 | 209 ms | 305 ms | 228 ms | 280 ms |

The same results as pages per second:

| Pages | Text and table | + chart | + photo | + chart and photo |
|---:|---:|---:|---:|---:|
| 1 | 3,780 | 2,614 | 3,318 | 2,702 |
| 50 | 6,001 | 4,360 | 4,100 | 3,246 |
| 100 | 6,266 | 4,284 | 4,910 | 3,813 |
| 200 | 5,484 | 4,151 | 5,071 | 3,298 |
| 500 | 4,765 | 3,247 | 4,687 | 3,517 |
| 1,000 | 4,776 | 3,279 | 4,391 | 3,570 |

Measured on a laptop with an Intel Core i5-1235U (2 fast and 8 efficient cores), Windows 11 and .NET 10.0.16, in normal
use with other programs open. All 24 cases were measured in turns, 30 times each, with pauses in between, so that a slow
phase of the computer affects every case and not only one. Half of the measurements are in these ranges:

| Pages | Text and table | + chart | + photo | + chart and photo |
|---:|---:|---:|---:|---:|
| 1 | 0.24 ms to 0.28 ms | 0.34 ms to 0.41 ms | 0.27 ms to 0.33 ms | 0.28 ms to 0.42 ms |
| 50 | 7.3 ms to 9.1 ms | 9.8 ms to 12 ms | 11 ms to 14 ms | 14 ms to 19 ms |
| 100 | 14 ms to 19 ms | 20 ms to 28 ms | 19 ms to 25 ms | 22 ms to 30 ms |
| 200 | 32 ms to 44 ms | 43 ms to 55 ms | 36 ms to 47 ms | 49 ms to 68 ms |
| 500 | 92 ms to 119 ms | 134 ms to 181 ms | 98 ms to 118 ms | 123 ms to 161 ms |
| 1,000 | 190 ms to 237 ms | 259 ms to 328 ms | 199 ms to 245 ms | 255 ms to 340 ms |

Repeating the whole measurement changes most medians by less than 15 %. Small differences between two columns therefore
mean nothing. A desktop computer or a server without other load gives faster and steadier results.

## What is measured

Every page has a heading, a justified paragraph of about 80 words and a table with 14 rows and 6 columns. The columns
of the results add to **every page**:

| | |
|---|---|
| Text and table | Nothing else. |
| + chart | A chart with two column series and a line over 12 months, 170 points high. |
| + photo | One of ten different PNG photos with 640 × 400 pixels, a bit over 100 KB each. |
| + chart and photo | Both. |

The measured time includes describing the document, loading the photos, the layout and writing the PDF to a memory
stream. The library is warmed up, as in a running application. The first document of a process takes longer, because
.NET compiles the code and the fonts are read.

## Memory

Memory that .NET allocates for one document in total. Most of it is short-lived and is reused by the garbage collector
while the document is generated:

| Pages | Text and table | + chart | + photo | + chart and photo |
|---:|---:|---:|---:|---:|
| 1 | 132 KB | 151 KB | 135 KB | 158 KB |
| 50 | 3.6 MB | 4.6 MB | 6.9 MB | 7.9 MB |
| 100 | 7.2 MB | 9.2 MB | 10.7 MB | 12.5 MB |
| 200 | 14.6 MB | 18.2 MB | 17.7 MB | 21.9 MB |
| 500 | 35.8 MB | 45.6 MB | 39.4 MB | 49.2 MB |
| 1,000 | 71.5 MB | 91.1 MB | 75.4 MB | 95.0 MB |

## File size

| Pages | Text and table | + chart | + photo | + chart and photo |
|---:|---:|---:|---:|---:|
| 1 | 38 KB | 43 KB | 149 KB | 153 KB |
| 50 | 263 KB | 382 KB | 1.3 MB | 1.5 MB |
| 100 | 482 KB | 719 KB | 1.6 MB | 1.8 MB |
| 200 | 919 KB | 1.4 MB | 2.0 MB | 2.5 MB |
| 500 | 2.2 MB | 3.3 MB | 3.3 MB | 4.4 MB |
| 1,000 | 4.3 MB | 6.6 MB | 5.4 MB | 7.8 MB |

A photo is stored once, however often it is used. Therefore the ten photos add about the same to a document with 100
pages and to one with 1,000.

## How large documents are generated

- **Pages are written as they are finished.** A finished page is compressed on another thread and goes to the output,
  so the finished PDF never has to fit into memory when you write to a file.
- **Long lists are prepared in parallel.** The rows of long tables and columns are built and measured on several threads,
  a short distance ahead of the page that is being filled.
- **Repeated work is remembered**: widths of words, fonts, images and SVG drawings.
- **The order of the output never depends on the threads.** The result is identical on every run.

## Advice

1. **Load images and templates once.** Keep `Image`, `SvgImage` and `PdfTemplate` instances in static fields or in a
   cache.
2. **Give one long list to one table or column.** From 128 rows or items on, the work is spread over several threads, and
   the table repeats its header on its own.
3. **Shrink photos before you add them.** A photo from a phone has 12 megapixels; a picture that is 8 cm wide needs about
   1,000 pixels at 300 dpi. JPEG files are embedded unchanged and cost almost no time.
4. **Leave `Compression` at `Fastest`** unless the size of the file matters more than the time.
5. **Write large documents to a file or stream.** `ToArray()` keeps the whole PDF in memory.
6. **Load data before you describe the document.** A database query inside a cell runs once for every row.
7. **For a console application that creates one large document**, `<ConcurrentGarbageCollection>false</ConcurrentGarbageCollection>`
   in the project file saves a little time.

## Run the benchmarks yourself

<!-- snippet kind=none -->
```text
dotnet run -c Release --project benchmarks/BlitzPdf.Benchmarks -- --report           the tables of this page, about 3 minutes
dotnet run -c Release --project benchmarks/BlitzPdf.Benchmarks                       BenchmarkDotNet, about 20 minutes
dotnet run -c Release --project benchmarks/BlitzPdf.Benchmarks -- --samples out      writes the 24 PDF files
```

The benchmarks use only the public API, so their [source code](../benchmarks/BlitzPdf.Benchmarks/BenchmarkReport.cs) is
also an example of a large report. BenchmarkDotNet measures one case after the other and gives more details, but needs a
computer without other load. Large documents use all cores.
