# diffra-serve

Serves a review bundle, which `diffra present bundle` makes, on `127.0.0.1`. `diffra present serve` runs it.

```console
dotnet tool install --global Diffra.Serve
diffra-serve <bundle-directory> --port 5055
```

- The port is 5055 unless given; 0 takes a free one, which it prints.
- It answers requests for this machine's own names only, and sends a strict Content-Security-Policy.
- It exits with 0 when stopped, 1 when it could not start, and 2 for wrong arguments.

`diffra` looks for `diffra-serve` on `PATH`. Set `DIFFRA_SERVE` to use another path.
