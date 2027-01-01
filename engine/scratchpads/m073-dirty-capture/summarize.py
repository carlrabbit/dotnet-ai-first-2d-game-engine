# Turns results/study.jsonl into the tables of SP1-FINDINGS.md:  python summarize.py [results/study.jsonl]
import json, sys

rows = [json.loads(l) for l in open(sys.argv[1] if len(sys.argv) > 1 else 'results/study.jsonl')]
ms = lambda ns: f"{ns / 1e6:.3f}"
med = lambda r, v, k: r[v][k]['median'] if r[v][k] else None

def table(title, head, body):
    print(f"\n### {title}\n")
    print('| ' + ' | '.join(head) + ' |')
    print('|' + '---|' * len(head))
    for line in body:
        print('| ' + ' | '.join(str(c) for c in line) + ' |')

for stage in ['scale', 'payload', 'pattern', 'repeat', 'dense', 'sequence', 'churn', 'parallel', 'cold', 'fragmented']:
    body = []
    for r in (x for x in rows if x['stage'] == stage):
        none = med(r, 'None', 'mutate')
        line = [r['write'], r['n'], r['payload'], r['pattern'][:4], r['repeats'], r['dirty'], f"{r['payloadBytes']}+{r['metadataBytes']}", ms(none)]
        for v in ['List', 'Flags']:
            m, c = med(r, v, 'mutate'), med(r, v, 'capture')
            line += [f"{(m - none) / r['dirty'] / r['repeats']:+.1f}", ms(c), f"{c / r['dirty']:.1f}", f"{c / m:.2f}"]
        alloc = max(max(r[v]['mutateAlloc']['median'] for v in ['None', 'List', 'Flags']), 0)
        calloc = max(r[v]['captureAlloc']['median'] for v in ['List', 'Flags'])
        line += [f"{alloc:.0f}/{calloc:.0f}"]
        body.append(line)
    table(stage, ['write', 'n', 'record bytes (sequence: length x 8)' if stage == 'sequence' else 'bytes', 'keys', 'rep', 'dirty', 'payload+meta B', 'mutate ms',
                  'L +ns/write', 'L capture ms', 'L ns/rec', 'L cap/mut', 'F +ns/write', 'F capture ms', 'F ns/rec', 'F cap/mut', 'alloc B mut/cap'], body)

body = []
for r in (x for x in rows if x['stage'] == 'accumulate'):
    step = r['None']['step']['median']
    line = [r['n'], r['payload'], r['rate'], r['write'], r['keys'], r['interval'], r['records'], f"{r['bytes'] / 1e6:.2f}", ms(step)]
    for v in ['List', 'Flags']:
        c = r[v]['capture']['median']
        line += [ms(c), f"{c / r[v]['step']['median']:.2f}", f"{c / r['interval'] / r[v]['step']['median']:.3f}"]
    body.append(line)
table('accumulate', ['n', 'bytes', 'rate/step', 'write', 'keys', 'steps', 'records', 'MB', 'step ms', 'L capture ms', 'L cap/step', 'L amortised', 'F capture ms', 'F cap/step', 'F amortised'], body)

table('idle (ns per call)', ['n', 'capacity', 'dirty', 'boundary', 'list', 'flags'],
      [[r['n'], r['capacity'], r['dirty'], f"{r['Boundary']['median']:.0f}", f"{r['List']['median']:.0f}", f"{r['Flags']['median']:.0f}"] for r in rows if r['stage'] == 'idle'])

table('retention', ['n', 'bytes', 'tracking', 'state MB', 'tracker allocated MB', 'buffer used MB', 'buffer held MB', 'first capture ms', 'first alloc MB', 'warmed ms', 'warmed alloc B'],
      [[r['n'], r['payload'], r['tracking'], f"{r['stateBytes'] / 1e6:.1f}", f"{r['trackerAllocated'] / 1e6:.2f}", f"{r['bufferLength'] / 1e6:.2f}", f"{r['bufferCapacity'] / 1e6:.2f}",
        ms(r['firstCapture']['median']), f"{r['firstAllocated'] / 1e6:.1f}", ms(r['warmedCapture']['median']), r['warmedAllocated']] for r in rows if r['stage'] == 'retention'])
