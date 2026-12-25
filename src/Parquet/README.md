# diffra-parquet

Reads one Apache Parquet file from standard input and writes its rows to standard output as a JSON
array. `diffra record` runs it for a dataset that reads from `parquet`.

```console
dotnet tool install --global Diffra.Parquet
diffra-parquet --column name --column time.mean < results.parquet
```

- `--column` names a column to read, and may repeat; without it every column is read. A type Parquet.Net
  cannot read fails only when its column is named.
- Columns nested in a struct become nested objects. A repeated column (a list or a map) is left out,
  since a table's cell holds one value.
- At most 1,000,000 rows and 256 MiB of uncompressed data are read; a larger file is an error.
- It exits with 0, or with 2 and a message on standard error.

`diffra` looks for `diffra-parquet` on `PATH`. Set `DIFFRA_PARQUET` to use another path.
