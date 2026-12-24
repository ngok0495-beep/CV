import assert from 'node:assert/strict';

let input = '';
for await (const chunk of process.stdin) input += chunk;
const services = JSON.parse(input).services;
const tracking = services['tracking-api'].environment;
const employee = services['employee-api'].environment;
assert.equal(String(tracking.TRACKING_UPDATE_INTERVAL_SECONDS), '3');
assert.equal(String(tracking.TRACKING_STEPS), '60');
assert.ok(Object.hasOwn(tracking, 'GOOGLE_MAPS_ROUTES_API_KEY'));
assert.ok(!Object.hasOwn(employee, 'GOOGLE_MAPS_ROUTES_API_KEY'));
console.log('Phase 11 Tracking environment is assigned to tracking-api');
