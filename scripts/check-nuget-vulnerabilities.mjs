import { spawnSync } from 'node:child_process';

const dotnet = process.env.DOTNET_EXE || 'dotnet';
const projects = [
  'BusBooking.sln',
  'gateway/Gateway.csproj',
  'contracts/BusBooking.Contracts.csproj',
  'tests/Messaging.Compatibility.Tests/Messaging.Compatibility.Tests.csproj',
];

for (const project of projects) {
  const result = spawnSync(dotnet, ['list', project, 'package', '--vulnerable', '--include-transitive', '--format', 'json'], {
    encoding: 'utf8',
    timeout: 120_000,
  });
  if (result.error || result.status !== 0) {
    throw new Error(`${project}: NuGet audit failed: ${result.error?.message || result.stderr || result.stdout}`);
  }
  const report = JSON.parse(result.stdout);
  const findings = [];
  function inspect(value) {
    if (Array.isArray(value)) return value.forEach(inspect);
    if (!value || typeof value !== 'object') return;
    if (Array.isArray(value.vulnerabilities)) findings.push(...value.vulnerabilities);
    for (const [key, child] of Object.entries(value)) {
      if (key !== 'vulnerabilities') inspect(child);
    }
  }
  inspect(report.projects);
  if (findings.length) {
    console.error(`${project}: ${findings.length} NuGet advisory finding(s)`);
    console.error(JSON.stringify(findings, null, 2));
    process.exitCode = 1;
  } else {
    console.log(`${project}: no NuGet advisories reported`);
  }
}
