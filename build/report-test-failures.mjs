// Publishes each failed test in the .trx files under a directory as a GitHub error annotation, so the reason is
// readable on the run page without searching the log.
import {readdirSync, readFileSync} from 'node:fs';
import {join} from 'node:path';

const root = process.argv[2] ?? 'artifacts/test-results';

const decode = text =>
  text
    .replace(/&#x([0-9a-f]+);/gi, (_, hex) => String.fromCodePoint(parseInt(hex, 16)))
    .replace(/&#(\d+);/g, (_, code) => String.fromCodePoint(Number(code)))
    .replace(/&lt;/g, '<')
    .replace(/&gt;/g, '>')
    .replace(/&quot;/g, '"')
    .replace(/&apos;/g, "'")
    .replace(/&amp;/g, '&');

// A failed command puts its whole output in the message: the start names the command, the end holds the error.
const shorten = text => (text.length <= 8000 ? text : `${text.slice(0, 1500)}\n[...]\n${text.slice(-6500)}`);
const escapeData = text => text.replace(/%/g, '%25').replace(/\r/g, '%0D').replace(/\n/g, '%0A');
const escapeProperty = text => escapeData(text).replace(/:/g, '%3A').replace(/,/g, '%2C');

for (const file of readdirSync(root, {recursive: true}).filter(name => name.endsWith('.trx'))) {
  const trx = readFileSync(join(root, file), 'utf8');
  for (const [, attributes, body] of trx.matchAll(/<UnitTestResult\b([^>]*?)(?<!\/)>([\s\S]*?)<\/UnitTestResult>/g)) {
    if (!/\boutcome="Failed"/.test(attributes)) continue;
    const name = decode(/\btestName="([^"]*)"/.exec(attributes)?.[1] ?? 'unknown test');
    const message = decode(/<Message>([\s\S]*?)<\/Message>/.exec(body)?.[1] ?? 'no message');
    console.log(`::error title=${escapeProperty(name)}::${escapeData(shorten(message))}`);
  }
}
