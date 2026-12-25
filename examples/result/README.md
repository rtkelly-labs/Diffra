# Record and result examples

`record.json` is one commit's record and `result.json` is what Diffra says when that commit is compared
with the one before it. `event.json` is that result in a CloudEvents envelope. CI checks all three against their schemas, and the engine's tests read them.
