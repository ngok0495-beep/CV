import assert from 'node:assert/strict';

let input = '';
for await (const chunk of process.stdin) input += chunk;
const config = JSON.parse(input);
assert.equal(config.networks.backend.internal, true, 'backend network must be internal');
for (const [name, service] of Object.entries(config.services)) {
  const ports = service.ports ?? [];
  if (name === 'nginx') {
    assert.equal(ports.length, 1, 'Nginx must be the only published port');
    assert.equal(String(ports[0].published), '8080');
    assert.equal(ports[0].host_ip, '127.0.0.1');
  } else {
    assert.equal(ports.length, 0, `${name} publishes a host port`);
  }
  const networks = Object.keys(service.networks ?? {});
  if (name !== 'nginx' && name !== 'gateway')
    assert.deepEqual(networks, ['backend'], `${name} must not join the ingress network`);
}
console.log('Phase 14 Compose port isolation passed: only Nginx binds loopback 8080.');
