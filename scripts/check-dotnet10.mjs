import assert from 'node:assert/strict';
import { readFileSync, readdirSync } from 'node:fs';
import { join, relative } from 'node:path';
import { fileURLToPath } from 'node:url';

const root = fileURLToPath(new URL('../', import.meta.url));
const sdk = JSON.parse(readFileSync(join(root, 'global.json'), 'utf8')).sdk.version;
assert.match(sdk, /^10\.0\.\d+$/);

const ignored = new Set(['.git', '.repo-git', '.vs', 'bin', 'obj', 'node_modules', 'dist']);
const projects = [];
const dockerfiles = [];
function visit(directory) {
  for (const entry of readdirSync(directory, { withFileTypes: true })) {
    if (entry.isDirectory()) {
      if (!ignored.has(entry.name)) visit(join(directory, entry.name));
    } else if (entry.isFile()) {
      const path = join(directory, entry.name);
      if (entry.name.endsWith('.csproj')) projects.push(path);
      if (entry.name === 'Dockerfile' && relative(root, path).replaceAll('\\', '/') !== 'deploy/nginx/Dockerfile')
        dockerfiles.push(path);
    }
  }
}
visit(root);
assert.ok(projects.length >= 20, 'Expected all service and test projects');
assert.ok(dockerfiles.length >= 15, 'Expected all .NET service and probe Dockerfiles');
for (const project of projects) {
  const content = readFileSync(project, 'utf8');
  assert.match(content, /<TargetFramework>net10\.0<\/TargetFramework>/,
    `${relative(root, project)} must target net10.0`);
  assert.doesNotMatch(content, /<TargetFrameworks>/,
    `${relative(root, project)} must not target another framework`);
}
for (const dockerfile of dockerfiles) {
  const content = readFileSync(dockerfile, 'utf8');
  assert.match(content, new RegExp(`^FROM mcr\\.microsoft\\.com/dotnet/sdk:${sdk.replaceAll('.', '\\.')}(?: AS build)?$`, 'm'),
    `${relative(root, dockerfile)} must use the pinned SDK`);
  if (relative(root, dockerfile).replaceAll('\\', '/') !== 'tests/Messaging.Compatibility.Tests/Dockerfile')
    assert.match(content, /^FROM mcr\.microsoft\.com\/dotnet\/(?:aspnet|runtime):10\.0\.16$/m,
      `${relative(root, dockerfile)} must use the patched .NET 10 runtime`);
}
const ci = readFileSync(join(root, '.github', 'workflows', 'ci.yml'), 'utf8');
assert.ok(ci.includes(`dotnet-version: '${sdk}'`), 'CI SDK must match global.json');
console.log(`.NET 10 verified: ${projects.length} projects, ${dockerfiles.length} Dockerfiles, SDK ${sdk}, runtime 10.0.16`);
