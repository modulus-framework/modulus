// `npm audit --audit-level=high` with dated exceptions, which npm does not support itself.
// Fails on any other high or critical advisory, and on these once they expire.
import {spawnSync} from 'node:child_process';

// domutils is fixed only in 4.1.0, which cheerio and renderkid cannot use yet. It runs while building the site,
// over our own pages. Keep the expiry date in step with ../../.trivyignore.
const exceptions = {
  'GHSA-42h4-gpjh-8xhf': '2027-03-01',
  'GHSA-67qx-9g9r-35qr': '2027-03-01',
};

const audit = spawnSync('npm audit --json', {shell: true, encoding: 'utf8', maxBuffer: 32 * 1024 * 1024});
const report = JSON.parse(audit.stdout);
if (!report.vulnerabilities) {
  console.error('npm audit did not return a report:', report.error ?? report.message ?? audit.stderr);
  process.exit(1);
}

const today = new Date().toISOString().slice(0, 10);
const failures = new Map();
for (const {via} of Object.values(report.vulnerabilities)) {
  // A string entry only names the dependency that carries the advisory, which is listed in its own right.
  for (const advisory of via) {
    if (typeof advisory !== 'object' || !['high', 'critical'].includes(advisory.severity)) continue;
    const id = advisory.url.split('/').pop();
    if (exceptions[id] > today) console.log(`Accepted until ${exceptions[id]}: ${advisory.name} ${id}`);
    else failures.set(id, `${advisory.severity} ${advisory.name}: ${advisory.title} (${advisory.url})`);
  }
}

for (const failure of failures.values()) console.error(failure);
process.exit(failures.size > 0 ? 1 : 0);
