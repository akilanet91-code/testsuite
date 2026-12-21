# TestFlow (WPF, .NET 8)

Requirements: Windows, .NET 8 SDK (or Visual Studio 2022 17.8+).

    dotnet run

## Windows
- **Test cases** (sub window of the Flow window, open it with the "Test cases" button): Import Excel, Run All / Run Selected / Stop, status counts, detail panel, Export Report (CSV), Template (blank Excel with sample rows).
- **Flow canvas** (main window, opens first): add nodes from the palette, drag, connect (right dot -> left dot). Click a node to open Properties / Advanced settings. **Double-click a node** (or right-click > "Open test cases", or the "Test cases" button with a node selected) to open that node's own test case window; each node has its own window, and opening it again brings it to the front. Advanced has retry count, delay, timeout, run condition, on-failure and Import Excel.
  The "Run imported test cases" node runs every imported scenario inside the flow.

## Stub service (generate a file from a node)
Palette node **🧪 Stub service (generate file)**: a node whose only job is to write the file; its settings are in the Properties tab. Put it before the file-check / CSV / DB nodes (or in place of a job that is not built yet). Any other node can also be turned into a stub from its Advanced tab.
Node > **Advanced** tab > **STUB SERVICE**. Tick "Enable stub service" and running that node writes a file instead of running its real action (use it to fake a job/app that has not been built yet, then chain file-check / CSV-vs-DB nodes after it).
- Output folder (relative = exe folder), File name (`{yyyyMMdd_HHmmss}` = date/time, `{var:x}` = saved value), Format: CSV / Delimited (any delimiter) / FixedWidth / Excel, header on/off, number of rows, simulated delay, seed (same data each run).
- Columns, one per line: `NAME=generator` (fixed width: `NAME=generator@length`). Generators: `seq:1`, `int:1-100`, `decimal:0-500:2`, `date:2024-01-01..2024-12-31:yyyy-MM-dd`, `choice:A|B|C`, `const:X`, `text:8`, `name`, `email`, `bool`, `guid`.
- **AS400 (spec + DB)** format: fixed-length records driven by a spec workbook (sheet `Mapping`, the same spec ExcelVerify uses: `TargetColumn, SourceColumn, DataType, Start, Length` + optional `Decimals, Storage, Align, Pad, Format, Default, Generator`). Sample: `Samples\StubSpec_AS400.xlsx`.
  - **FSD spec sheet (Header / Detail / Trailer):** the spec file can be the interface sheet itself (e.g. sheet `UT_RIM_APPL`): tables with `S/N, Field Name, Descriptions, Data Type, Format, Length, Start Posn, Occur, Default Value, Remarks`. A row `Header` / `Trailer` above a table names it, the unnamed table is the Detail, a `Total Length` row ends a table. Columns are found by name; `eMgr Length` is ignored. `Format` `X(n)` = text, `9(n)` = number zero padded, `9(n,m)` = n digits with m implied decimals (tick "Write a decimal point" for an explicit `.`); an optional **`Data Format`** column (also `Date Format`) with a pattern such as `yyyyMMdd`, `YYYYMMDDHHMMSS`, `yyyy-MM-dd HH:mm:ss` or `DD/MM/YYYY` makes the field a date (now / DB value) and wins over the Remarks text, which is still understood (`Date format "YYYYMMDDHHMMSS"`); a warning is logged when the pattern's width differs from `Length`; in the one-table `Mapping` sheet the same pattern goes in `Format` (or `DataFormat`). `Default Value` `Spaces` / `Zeros` / text is used when there is no DB value. Header and trailer records are built from their tables: defaults, today's date, `TOTRECS` = detail record count; other trailer values via the `DB Column` cell: `COUNT` or `SUM(DetailField)`. Sample: `Samples\StubSpec_FSD_UT_RIM_APPL.xlsx` (only the fields visible in the screenshot, plus example rows: replace with your full sheet).
  - **DB Column:** add a column headed `DB Column` to the sheet and type, per Detail field, the SELECT column that fills it (blank = same name as the field). Or fill the node's **Column map** box with `FIELD=DB_COLUMN` lines (no change to the spec file needed; it wins over the sheet).
  - **DB data:** give a `SELECT` and each spec field is filled from the result column named in `SourceColumn` (blank = same as `TargetColumn`); one record per row (`Max DB rows`, 0 = all). A mapped column the SELECT does not return is an error that lists the returned columns. Fields without a DB value use `Default`, then `Generator`, then a value made from `DataType`. Without a SELECT every record is generated. The DB is the one in `appsettings.json` (SQL Server); `{var:x}` works inside the SELECT.
  - **AS400 details:** Encoding ASCII / UTF-8 / EBCDIC-037 / 500 / 1140; record end CRLF, LF or none (pure fixed records); `Storage` Display, Zoned (implied decimal point, sign overpunch) or Packed (COMP-3); zero or space padding; date formats such as `yyyyMMdd`.
  - **Header / trailer record:** templates such as `HDR{date:yyyyMMdd}` and `TRL{count:6}{sum:BALANCE:12}` (`{pad:5}` = spaces), padded to the record length, matching HeaderTrailerVerify.
- The created path is saved as `{var:stubFile}` (name configurable) for later nodes. The settings are saved in the flow JSON.

## Excel columns (each node has its own imported file)
Id, Name, Description, Type (CtrlMJob | ExeRunner | ExeWithFileCheck | ApiCall | FileCheck), CtrlMJobName, CtrlMArguments,
TimeoutSeconds, ExpectedExitCode, ApiUrl, HttpMethod, RequestBody, RequestHeaders, ExpectedStatusCode,
ExpectedResponseContains, ExePath, ExeArguments, FileCheckFolder, FileNamePattern, FileWaitSeconds

## Control-M
Runner.CtrlMCommand (Runner.cs) is the CLI that is started as: <CtrlMCommand> "<CtrlMJobName> <CtrlMArguments>".
Point it at your site's command or wrapper script.

## Verify generated Excel against a spec (ML)
Node / Type `ExcelVerify`: finds the newest file matching FileNamePattern in FileCheckFolder and checks it against the
spec workbook in SpecFile (sheet "Mapping": TargetColumn, SourceColumn, DataType, Required, Pattern, ExpectedValue).
Rules are checked in plain C#; ML.NET (char n-gram similarity) is used only to suggest headers that do not match exactly,
and those are reported as "please confirm". Relative paths resolve from the exe folder.
Try it: import Samples\TestCases_ExcelVerify.xlsx and run it - Samples\Generated_Sample.xlsx has deliberate errors.
Chain it after a "Run EXE" node so the exe creates the file first.

### Generated text files (any delimiter)
ExcelVerify checks Excel, fixed-width text and ANY delimited text. Test-case columns:
- Delimiter: blank = auto-detect (, tab | ; ~ ^ : # space); or tab / pipe / comma / semicolon / space / colon / tilde / caret,
  or any literal text, including several characters such as ~|~ . (Excel trims cells, so write a space delimiter as "space".)
- HasHeader: blank or Yes = first line is the header; No = columns are taken from the spec Mapping sheet, in row order.
Lines with a different field count than the header are reported as "Format" issues (usually a wrong delimiter).
Fixed-width: put numeric Start (1-based) and Length columns in the spec Mapping sheet.
Limit: a quoted value cannot span several lines.

### CSV files: generate the test cases from a CSV
Button **CSV -> Test Cases** (Test cases window toolbar). Pick a known-good CSV (or any delimited text file); the app reads it with the same reader as `ExcelVerify` (`CsvTestGenerator.cs`) and writes two workbooks:
- `<name>_Spec.xlsx`: sheet `Mapping`, one row per column. `DataType` (bool / int / decimal / date / text), `Required` (Yes when no value is empty), `Pattern` (email shape when every value looks like an email) and `ExpectedValue` (when every row has the same value) are learned from the data.
- `<name>.xlsx`: sheet `TestCases` with `ExcelVerify` cases: the exact file, the newest `*.csv` in the folder (chain it after a Run EXE node), and the file read as comma separated.
Import the test case file with Import Excel and run it. Review the spec first: rules are guesses, so errors in the sample become rules.
Try it: import `Samples\TestCases_CsvGenerated.xlsx` (made from `Samples\Valid_Orders.csv`). `Samples\Generated_Sample.csv` has deliberate errors and fails it.

### Verify a CSV report against the database
Node / Type `CsvDbCompare` (palette: "Compare CSV report vs database"). It reads the newest file matching `FileNamePattern` in `FileCheckFolder` (waits `FileWaitSeconds`), runs `DbQuery` and compares EVERY mapped column of every record. Chain it after a "Run EXE" node that creates the CSV. The database comes from `appsettings.json`.
- `Delimiter` blank = auto-detect (or comma / pipe / tab / any text); `HasHeader` Yes (default) reads the column names from the first line.
- `ColumnMap`: one `DbColumn=CsvHeader` per line, e.g. `CUST_NM=FullName`. Blank = every DB column against the CSV header of the same name. With `HasHeader` = No the CSV columns are taken from the order of `ColumnMap`.
- `KeyColumn`: DB column that identifies a record, so rows are paired by key. Blank = by order. `IgnoreColumns`: DB columns to skip.
- Numbers compare as numbers (`Tolerance`), dates as dates, others as text (`CompareMode` Text / TextIgnoreCase forces text).
- Reported: wrong values (CSV vs DB), records only in the CSV, rows only in the DB, columns not found in the CSV or the query.
Duplicate keys in the CSV (or in the DB result) are allowed: the 1st CSV record with a key is paired with the 1st DB row with that key, the 2nd with the 2nd, and so on (add an `ORDER BY` so both sides have the same order). Extra records on one side are reported; later duplicates are labelled `(#2)`, `(#3)`.
`ExpectedValues` (`CsvHeader=value`, one per line) checks values typed in the Excel row against the CSV records, with no `DbQuery` and no `ColumnMap` needed: leave `DbQuery` blank for a CSV-only check, or fill both. Several records: separate them with a blank line or `---`; each must match a different CSV record, and `KeyColumn` (a CSV header when `DbQuery` is blank) picks the record. `{any}`, `{notnull}`, `{null}` work. Sample case 6 in `TestCases_EndToEnd.xlsx`.
Try it: import `Samples\\TestCases_CsvDbCompare.xlsx` (inline-values query, works on any SQL Server; cases 1 and 4 pass, cases 2 and 3 have deliberate errors). Format checks of the CSV itself stay in `ExcelVerify`.

### End-to-end sample: console app -> file check -> CSV check -> DB compare
Import `Samples\\TestCases_EndToEnd.xlsx` (Windows, start TestFlow from its folder). Case 1 runs `Samples\\SampleApp\\CreateOrders.cmd` (writes `Samples\\Output\\orders_report.csv`), case 2 checks the file, case 3 checks the CSV format against a spec, case 4 compares the CSV with DB values (pass), case 5 has one different value (fail demo). Case 6 checks fixed expected values in the CSV (no DB), cases 7-8 compare an Excel file (`Samples\\Orders_Expected.xlsx`) with the DB (`DbExcelCompare`; 7 passes, 8 has one different value).

### Compare two fixed-width files
Node / Type `FixedFileCompare` ("Compare two fixed-width files"). The ACTUAL file is the newest match of `FileCheckFolder` + `FileNamePattern` (e.g. what a console app just generated, `FileWaitSeconds` to wait); `ExpectedFile` is the expected one. Both are cut with the same `FieldLayout` (`NAME=start,length[,dec:N][,date:fmt]`, one per line, start is 1-based) and compared field by field (`CompareMode`, `Tolerance`, `IgnoreColumns`); `SkipHeaderLines` / `SkipTrailerLines` apply to both. `KeyColumn` pairs records by a field (duplicate keys are paired in order), blank = by line order. Blank `FieldLayout` = every line compared as text. Reported: differing fields (expected vs actual), records only in one file, short lines. Try it: import `Samples\\TestCases_FixedFileCompare.xlsx`.

### PDF files
`ExcelVerify`, `HeaderTrailerVerify` and `FixedFileDbCompare` also read PDF files (`FileNamePattern` = `*.pdf`). The text layer is read by the app's own parser (`PdfTextReader.cs`, no extra library, no OCR):
- Table-style PDF (`ExcelVerify`): words on the same line are split into columns where the gap is wide (a TAB), so leave `Delimiter` blank (auto-detect) or use `tab`.
- Fixed-width layouts (spec with Start + Length, `HeaderTrailerVerify`, `FixedFileDbCompare`): characters are placed by their position on the page, so use a monospaced font in the PDF for exact positions.
- All pages are read in order, top to bottom. Scanned PDFs (images only) have no text layer and are reported as "nothing to read".
- Not supported: encrypted PDFs, scanned PDFs, text inside form XObjects, rotated text, LZW/ASCII85 streams, fonts without a ToUnicode map that use a custom 2-byte encoding.
- Limit: an empty cell in a PDF table leaves no text, so that line has fewer fields and is reported as a "Format" issue.
Try it: import `Samples\TestCases_ExcelVerify.xlsx` (case 7, `Samples\Generated_Sample.pdf`).

## Compare an API value with the database
Node / Type `ApiDbVerify` (palette: "Compare API value vs database"). It calls the API, reads one value from the JSON response,
runs a SQL query and checks that both values are equal.
- `ApiJsonPath`: where the value is in the response, e.g. `data.balance` or `items[0].id`.
- The database is NOT set in the Excel file or the node: it comes from `appsettings.json` (SQL Server connection string, see "Database configuration" below).
- `DbQuery`: SQL returning the value (first row used). Use `{api:path}` to pass a value from the response into the query,
  e.g. `SELECT Balance FROM Accounts WHERE AccountId = {api:data.accountId}`. It is sent as a SQL parameter, not pasted into the text.
- `DbColumn`: column to compare (blank = first column).
- `CompareMode`: `Text` (default), `TextIgnoreCase`, `Numeric` (with `Tolerance`), or `Date` (date part only).
Use a read-only database account. The connection string is saved in the flow file in plain text.

## Compare all database columns with an Excel file
Node / Type `DbExcelCompare` ("Compare database rows vs Excel"). It runs `DbQuery` (any number of rows and columns) and compares EVERY
column of every row with the Excel file in `ExpectedFile`. Excel headers must match the query's column names (case does not matter).
- `KeyColumn`: column that identifies a row (e.g. AccountId). Rows are paired by it. Blank = compare by row order.
- `IgnoreColumns`: comma separated columns to skip (e.g. UpdatedAt,CreatedBy).
- Numbers are compared as numbers (`Tolerance` = allowed difference), dates as dates, other values as text (`CompareMode` Text / TextIgnoreCase forces text).
- Reported issues: wrong value (DB vs Excel), row only in DB, row only in Excel, column missing in Excel.
Excel 97-2003 (`.xls`) files are read too (expected data, generated reports, the response catalog and imported test cases) through ExcelDataReader (MIT licence, pure managed code, works offline; see `LocalPackages\\README.txt` to build without internet); `.xlsx` and `.xlsm` work as before. Report-style sheets (title lines such as Report ID / Report Name / Record Count above the table, merged headers) are supported: the header row is found automatically, or set `HeaderRow` (e.g. `6`); a merged header owns the empty columns up to the next header. Sample: `Samples\\TestCases_ReportExcel.xlsx` with `Samples\\RIMDECLARATIONAUDIT.xls`.
Generated Excel + column map: leave `ExpectedFile` blank and fill `FileCheckFolder` + `FileNamePattern` (default `*.xlsx`, `FileWaitSeconds` to wait) to compare the newest generated file. `ColumnMap` (one `DbColumn=ExcelHeader` per line, blank = same names) pairs columns whose names differ; `KeyColumn` is then the DB column that identifies a row. Samples: cases 9-10 in `TestCases_EndToEnd.xlsx`.
Try it: import `Samples\TestCases_DbExcelCompare.xlsx` (the query uses inline values, so it works on any SQL Server; row 3 has a deliberate error).

## Compare API response fields with database columns (names can differ)
Node / Type `ApiDbCompare` ("Compare API response vs database (many fields)").
- `ApiRecordsPath`: where the records are in the response, e.g. `data.items`. Blank = the response itself (a list, or a single object).
- `DbQuery`: SQL returning the rows to check. `{api:path}` passes a value from the response root as a SQL parameter (handy for a single-record API).
- `ColumnMap`: one `DbColumn=api.path` pair per line, e.g. `CUST_NM=customer.name`. Blank = every DB column is compared with the API field of the same name.
- `KeyColumn`: DB column that identifies a row (must be in `ColumnMap`), so rows are paired by key. Blank = by row order.
- Numbers compare as numbers (`Tolerance`), dates as dates, others as text (`CompareMode` Text / TextIgnoreCase forces text).
- Reported: wrong values, rows only in DB or only in the API, and API fields that are not found.
`ApiCall` (REST request) also supports `ResponseCodePath` + `ExpectedResponseCode` (e.g. `status` = `SUCCESS`), `ResponseMessagePath` + `ExpectedResponseMessage`, `MessageMatch` and `ResponseCatalog`: when any of them is filled, the same checks as `ApiDbCompare` run (without a database query). Otherwise `ApiCall` behaves as before.
Duplicate keys in the API response (or in the DB result) are allowed in `ApiDbCompare`: the 1st record with a key is paired with the 1st DB row with that key, the 2nd with the 2nd, and so on (add an `ORDER BY` so both sides have the same order). Extra records on one side are reported as `in API response but not in database` or the reverse; later duplicates are labelled `(#2)`, `(#3)`.
In the Flow window, an API answer other than HTTP 200 also writes a line to the log (`API returned HTTP 400 for “name”: “message”`; FAIL when it was not the expected status, INFO when the test expects it), and every imported test case writes its result line to the log.
When the HTTP status is not the expected one, the issue also shows what the API said: `ResponseMessagePath` if set, else a common error field (`message`, `error.message`, `errors[0].message`, `error`, `detail`, `title`...), else the first 300 characters of the body.
`ExpectedValues` (`COLUMN=value`, one per line) is also checked against the rows of `DbQuery` when `DbCheckQuery` is blank: one row must hold every value (`{any}`, `{notnull}`, `{null}`, `{today}`, `{api:path}` work). `ColumnMap` = `{skip}` checks only these values.
For a list, write one record per row and separate the records with a blank line or `---`. Every record must match a different DB row; start each record with the `KeyColumn` value (e.g. `USER_ID=1`) to pick the row, otherwise the first unused row that matches is used. Sample case 4.
Try it: import `Samples\TestCases_ApiDbCompare.xlsx`.

## Console app processed a fixed-position file and updated the DB: check the DB against the file
Node / Type `FixedFileDbCompare` ("Compare fixed-width file vs database"). Chain it after a "Run EXE" node that starts your console app.
It reads the newest file matching `FileNamePattern` in `FileCheckFolder`, cuts each record by position and compares every field with the
database rows returned by `DbQuery` (run after the app finished).
- `SkipHeaderLines` / `SkipTrailerLines`: lines at the start / end of the file that are not records.
- `FieldLayout`: one field per line: `DbColumn=start,length` (start is 1-based), e.g. `ACCT_NAME=7,20`.
  Options: `dec:N` = the value has N implied decimals (`0000010050` with `dec:2` = 100.50); `date:yyyyMMdd` = convert the text to a date.
- `KeyColumn`: DB column (must be in `FieldLayout`) that identifies a record, so rows are paired by key. Blank = by order.
- Numbers compare as numbers (`Tolerance`), dates as dates, others as text. Spaces around a value are trimmed.
- Reported: wrong values (file vs DB), records only in the file, rows only in the DB, lines shorter than the layout.
Try it: import `Samples\TestCases_FixedFileDb.xlsx` (uses `Samples\Accounts_Input.txt`).

## Multiple databases
Add named connections next to the default one in `appsettings.json`, then name the database in the query.
```json
{
  "Database": {
    "ConnectionString": "Data Source=localhost;Initial Catalog=Bank;Integrated Security=True;TrustServerCertificate=True",
    "Connections": {
      "Bank": "Data Source=localhost;Initial Catalog=Bank;Integrated Security=True;TrustServerCertificate=True",
      "Risk": "Data Source=RISKSRV;Initial Catalog=RiskDb;User Id=tester;Password=***;TrustServerCertificate=True"
    }
  }
}
```
| Query | Runs on |
|---|---|
| `SELECT * FROM Customer` | default `ConnectionString` |
| `SELECT * FROM Risk..Customer` | `Risk`, default schema |
| `SELECT * FROM Risk.sales.Customer` | `Risk`, schema `sales` |
| `SELECT * FROM Risk...Customer` | `Risk` (three dots work like two) |

- The name is a key in `Connections`, or that connection's database name (`RiskDb..Customer`) when only one connection uses it. Case does not matter.
- Joins across databases work only when their connections have the same `Data Source`; the query then runs on the first one named, with that login. Put the database name on every table in such a query.
- Databases on different servers cannot be joined in one query. Use separate test cases or nodes.
- An unknown name is left as written, so SQL Server's own cross-database syntax still works on the default connection.
- `ConnectionString` is optional when every query names its database.
- `TESTFLOW_DB_CONNECTION_<Name>` overrides one named connection (e.g. `TESTFLOW_DB_CONNECTION_Risk`).
- Works in `DbQuery`, `DbCheckQuery` and the AS400 stub SELECT.

## API mock stub (HTTP)
Set a Stub service node's **File format** to `API mock (HTTP)`. The stub listens on a local address (default `http://localhost:8080/`) and answers
HTTP calls from a **routes workbook** (sheet `Routes`, sample `Samples\ApiRoutes_Sample.xlsx`), in place of an API that is not built yet.
Put it before the API test nodes; the address is saved as `{var:stubFile}` (the node's *Save as*, without the last `/`), so a test case can call
`{var:stubFile}/api/accounts/1001`.

| Column | Meaning |
|---|---|
| `Name` | shown in the log |
| `Method` | GET / POST / PUT / DELETE / PATCH ...; blank or `*` = any |
| `Path` | `/api/accounts/{id}` (`{id}` = one segment, read as `path.id`), `*` = anything, blank = any |
| `Match` | optional, one condition per line, all must be true: `key=value`, `key~text` (contains), `key` (present). Keys: `path.id`, `query.q`, `header.Name`, `json.a.b[0].c`, `xml.Parent/Child`, `body`, `method` |
| `Status` | HTTP status, default 200 |
| `ContentType` | default from the body: JSON `{`/`[`, XML `<`, else text |
| `Headers` | extra response headers, `Name: value` per line |
| `Response` | body (JSON / XML / text) or a file name next to the workbook. Placeholders: `{req:path.id}` `{req:query.x}` `{req:header.X}` `{req:json.a.b}` `{req:xml.A/B}` `{req:body}` (`{req:json.a\|default}` = fallback), `{now:yyyy-MM-dd}`, `{guid}`, `{var:x}`. Values are escaped for JSON / XML bodies |
| `DelaySeconds` | optional wait before answering (slow API) |

The first matching row wins, so put specific rows first and a catch-all (`Path` `*`) last; a call with no matching row gets a 404 and a logged failure.
**Calls to wait for**: 0 = answer in the background until the run ends or Stop; N = the node waits until N calls were answered (fails after *Fail if no call for* seconds).
Each request / response can be saved to the node's output folder. A host other than `localhost` (e.g. `http://+:8080/`) needs administrator rights, or `netsh http add urlacl url=http://+:8080/ user=<you>`.

## MQ stub: reply to XML requests (local folder, no AS400 / ODBC)
Set a Stub service node's **File format** to `MQ reply (AS400 data queue)` and pick a **queue folder** (default `Samples\MqLocal`).
The stub stands in for the AS400 program: it watches the sub folder `request`; every file dropped there (the caller writes it, or you copy one in by hand,
e.g. `Samples\MqLocal\sample_request.xml`) is read, removed, matched against the reply sheet and answered by
`reply\<request file name>.reply.xml` (written complete, under a temporary name first). Oldest file first. No AS400, ODBC driver,
connection string or `System.Data.Odbc` is used.

**Receiving removes the request file.** Old files already in `request` are answered too.

Reply sheet (`Replies`); samples: `Samples\\MqReplies_EAI.xlsx` (EAI `SvcRq` / `SvcRs`) and `MqReplies_Sample.xlsx`.
The first matching row wins.

| Column | Meaning |
|---|---|
| `Name` | shown in the log |
| `Request` | a sample request XML (or a file name). Only used to take match values from |
| `Match` | blank = same `SvcRq/ChannelId` and `SvcRq/SvcCode` as the sample. A path (`RIMRq/CIFNo`) = same value as the sample. `path=value` = that value. `*` = any request |
| `Response` | the reply XML, or the name of an XML file next to the workbook (cells hold at most 32767 characters) |
| `Copy` | `ResponsePath=RequestPath` per line; `:18` pads with leading zeros. Blank = `SvcRs/SvcRqId=SvcRq/SvcRqId`. `-` = nothing |
| `DelaySeconds` | optional, to test timeouts |

- Paths: `SvcCode`, `SvcRq/SvcCode`, `Header/@id`. Namespaces and name case are ignored. Values are compared case sensitively.
- Everything in the Response that is not copied or a placeholder is sent exactly as written.
- Placeholders in the reply: `{req:path}`, `{now:yyyyMMddHHmmss}`, `{guid}`, `{var:name}`.
- **Requests to wait for** = 0: the node passes once connected and answers while the following nodes run; the listener stops when
  the flow ends (with "Run node", when you press Stop). N: the node waits until N requests are handled.
- A request that matches no row, or is not XML, gets no reply, is logged as FAIL and fails the stub.
- Requests and replies are saved in the output folder (they may contain customer data).
- Request queue must be non-keyed. For a keyed reply queue fill the key path and key length.

## Database (SQL Server only)
All database checks use SQL Server through `Microsoft.Data.SqlClient`. The connection string is in `appsettings.json`. Values from `{api:path}` in a query are sent as SQL parameters (`@p0`, `@p1`, ...) automatically.

## Check API responses against predefined data (code, message) and the database
Node / Type `ApiDbCompare` ("Check API response: code, message, database"). One test case = one scenario (success, validation error, not found...), so list every response your API can give.
Each check only runs when its setting is filled in:
- **HTTP status**: `ExpectedStatusCode`. Optional `ExpectedResponseContains` (text anywhere in the body).
- **Response code**: `ResponseCodePath` (where it is in the JSON, e.g. `header.responseCode`) and `ExpectedResponseCode` (e.g. `00`).
- **Response message**: `ResponseMessagePath` (blank = the whole body) and the predefined text in `ExpectedResponseMessage`. `MessageMatch` = `Equals` (default), `EqualsIgnoreCase` or `Contains`.
- **Message catalog**: instead of typing the message in every case, point `ResponseCatalog` to an Excel file with the columns `Code`, `Message`.
  If `ExpectedResponseMessage` is blank, the message is looked up by `ExpectedResponseCode` (or by the code found in the response).
- **Database** (optional, only when `DbQuery` is filled): success case = compare response fields with columns (`ApiRecordsPath`, `ColumnMap`, `KeyColumn`, see above).
  Error case = set `ExpectNoDbRows` to `Yes`: the query must return no rows (nothing may be saved).
All results of a case are shown together, e.g. `HTTP 200 | code 00 | message "Success" (catalog) | DB: 3 row(s) vs 3 API record(s), 6 column(s), 3 fully match`.
Try it: import `Samples\TestCases_ApiResponses.xlsx` (uses `Samples\ResponseCatalog.xlsx`).

## Troubleshooting: "Microsoft.Data.SqlClient is not supported on this platform"
This happens when the app finds only the reference stub of the SQL client and not the real Windows assembly.
1. Run the app from the full build folder (`bin\Debug\net8.0-windows\win-x64\` or the publish folder), not from a copy of the .exe alone. The `runtimes` folder next to it must stay.
2. Rebuild after deleting the `bin` and `obj` folders (`dotnet clean`, then `dotnet run`). The project now sets `RuntimeIdentifier` = `win-x64`, so the build copies the real assembly.
3. If you publish a single file, use `dotnet publish -r win-x64 --self-contained false -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true`.
4. Run it on Windows. The WPF app (`net8.0-windows`) does not run on Linux or macOS.

## JSON paths (ApiJsonPath, ResponseCodePath, ResponseMessagePath, ApiRecordsPath, ColumnMap, {api:...})
Property names are not case-sensitive. Example response:
```json
{ "status": "ok", "data": { "items": [ { "id": 1, "name": "A", "tags": ["x","y"] }, { "id": 2, "name": "B" } ], "total": 2 } }
```
| Path | Result | Meaning |
|---|---|---|
| `data.items[0].name` | A | index |
| `data.items[1].name` | B | index |
| `data.items[-1].name` | B | last item |
| `data.items.name` | A | array without index: first item that has the field |
| `data.items[].name` or `[*]` | A | first item |
| `items[id=2].name` | B | first item whose `id` is 2 |
| `data.items.tags[1]` | y | array inside an array item |
| `name` | A | a bare field name that is not at the top is searched anywhere in the response |
| `items.name` | A | the first part is searched anywhere, then the rest is followed |
| `..id` | 1 | always search anywhere |
| `$.data.total` | 2 | a leading `$.` is allowed |
A list at the top of the response works the same way: `[0].title`, `title`, `[id=8].title`.
Exceptions: `ColumnMap` paths are relative to each record and are NOT searched anywhere (a missing field is reported as missing).
When a path is not found, the message lists the top-level field names to help you fix it.

## Database configuration (appsettings.json)
The connection string is not a column in the Excel test cases. All database checks read it from `appsettings.json`, which is copied next to the exe:
```json
{
  "Database": {
    "ConnectionString": "Data Source=localhost;Initial Catalog=Bank;Integrated Security=True;TrustServerCertificate=True"
  }
}
```
- The file is read on every run, so you can edit it (in the build folder) without restarting the app.
- The environment variable `TESTFLOW_DB_CONNECTION` overrides the file, which keeps the password out of it.
- Old Excel files that still have `DbProvider` or `DbConnectionString` columns still import: those columns are ignored.
- If no connection string is found, the test fails with a message that names the file to edit.

## Notes on database compare
- `{api:path}` in `DbQuery` may be written with or without quotes: `WHERE ID = {api:id}` and `WHERE ID = '{api:id}'` both work (the value is always sent as a SQL parameter).
- SQL `bit` columns are read as `true` / `false`, so they match a JSON boolean (`true`) and a `1` / `0`.
- `datetimeoffset` is read as `yyyy-MM-dd HH:mm:ss`; `binary` columns as hex text.

## Check that a record is already in the database
Two ways, both read the SQL Server connection string from `appsettings.json`:
- **Node / Type `DbRecordCheck`** ("Check record exists in database"): `DbCheckQuery` finds the record, `DbCheckExpect` is `Exists` (default) or `NotExists`.
  Put it before an API or console-app node to check that the data you need (or a duplicate you want to avoid) is in the database.
- **Pre-check inside an `ApiDbCompare` case**: fill `DbCheckQuery` / `DbCheckExpect` in the same Excel row. The check runs BEFORE the API call.
  If it fails, the case fails with "DB pre-check failed, API not called". Typical use: record C001 already exists (`Exists`), then the API must answer "already exists" (`ExpectedResponseCode` / `ExpectedResponseMessage`).
`DbCheckQuery` examples: `SELECT 1 FROM CUSTOMER WHERE CUST_NO = 'C001'` (a row means the record exists) or `SELECT COUNT(*) FROM CUSTOMER WHERE CUST_NO = 'C001'` (the number is used, 0 means not found).
Try it: import `Samples\TestCases_RecordExists.xlsx`.

## Validate that a record was inserted, with the values defined in Excel
`DbRecordCheck` (and the `DbCheck...` columns of an `ApiDbCompare` case) can also compare the record's columns with the expected values written in the Excel row:
- `DbCheckQuery`: finds the inserted record and returns its columns, e.g. `SELECT * FROM CUSTOMER WHERE CUST_NO = 'C001'`.
- `DbCheckExpect`: `Exists` (default) or `NotExists`.
- `ExpectedValues`: one `COLUMN=value` per line (Alt+Enter in the cell), e.g.
```
CUST_NAME=Ann Lee
BAL_AMT=1500.50
STATUS_CD=A
CREATED_AT={today}
REMARK={null}
ROW_ID={notnull}
```
  Special values: `{notnull}` (must have a value), `{null}` (must be NULL or empty), `{today}` (must be today's date), `{any}` (only the column must exist), `{api:path}` (value from the API response).
  Other values are compared like the other checks: numbers as numbers (`Tolerance`), dates as dates, text exactly (spaces around are ignored).
- If the query returns several rows, one of them must match every expected value.
- `DbCheckWhen` (ApiDbCompare only): `Before` (default, record check before the API call) or `After` (after the API call, so the query and the values can use `{api:path}`, e.g. the id returned by the API).
- Only the columns listed in `ExpectedValues` are checked. A listed column that the query does not return is reported with the names the query did return.
Try it: import `Samples\TestCases_InsertValidation.xlsx`.

## Chaining API calls (use a value from one response in the next step)
Column `SaveAs` (ApiCall, ApiDbVerify, ApiDbCompare): one `NAME=json.path` per line, e.g. `refNo=data.referenceNo`.
Use it later as `{var:refNo}` in ApiUrl, RequestBody, RequestHeaders, DbQuery, DbCheckQuery, ExpectedValues, ExpectedResponseContains.
- Values live for one run (Run All / Run Selected / Run Flow) and are cleared when the next run starts, so nothing is reused by accident.
- In SQL fields the value has single quotes doubled, so `WHERE REF_NO = '{var:refNo}'` is safe.
- A step that uses `{var:x}` before anything saved it fails with a clear message (it never runs with an empty value).
- Saving happens only on a 2xx response; a non-2xx response fails on its status as usual.
- Try it: import Samples\TestCases_ChainedApi.xlsx (point the URLs at your API). Run steps in order with Run All.

## Third-party licences
ClosedXML (MIT), ExcelDataReader (MIT). `.xls` reading needs no internet at run time; only the first restore of the packages does (or copy the `.nupkg` files into `LocalPackages`).
