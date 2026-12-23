// Publishes, as one GitHub notice, the slowest test assemblies and those that started but never finished, read from
// the console output of `dotnet test --verbosity normal`. For finding where a slow or timed-out test step went.
import {readFileSync} from 'node:fs';

const log = readFileSync(process.argv[2], 'utf8');
const running = new Map();
const finished = [];
for (const [, elapsed, event, name] of log.matchAll(/\[xUnit\.net (\d+:\d+:\d+)\.\d+\]\s+(Starting|Finished):\s+(\S+)/g)) {
  // Both target frameworks report under the same assembly name, so count rather than flag.
  running.set(name, (running.get(name) ?? 0) + (event === 'Starting' ? 1 : -1));
  if (event === 'Finished') {
    const [hours, minutes, seconds] = elapsed.split(':').map(Number);
    finished.push({name, seconds: hours * 3600 + minutes * 60 + seconds});
  }
}

const slowest = finished.sort((a, b) => b.seconds - a.seconds).slice(0, 15);
const unfinished = [...running].filter(([, count]) => count > 0).map(([name]) => name);
const lines = [
  `${finished.length} test runs finished, ${unfinished.length} assemblies did not.`,
  ...unfinished.map(name => `did not finish: ${name}`),
  ...slowest.map(({name, seconds}) => `${seconds}s ${name}`),
];
console.log(`::notice title=Test timings::${lines.join('%0A')}`);
