import assert from 'node:assert/strict';

const auth = Buffer.from(`${process.env.RABBITMQ_USER}:${process.env.RABBITMQ_PASSWORD}`).toString('base64');
const url = 'http://rabbitmq:15672/api/queues/%2F/ticket-integration-v1_error';
let count = 0;
for (let attempt = 0; attempt < 45; attempt++) {
  const response = await fetch(url, { headers: { authorization: `Basic ${auth}` } });
  if (response.ok) {
    const queue = await response.json();
    count = Number(queue.messages ?? 0);
    if (count >= 1) break;
  } else assert.equal(response.status, 404, 'RabbitMQ management query failed');
  await new Promise(resolve => setTimeout(resolve, 1000));
}
assert.ok(count >= 1, 'Poison event did not reach the finite-retry error queue');
console.log(`Phase 14 poison event reached ticket-integration-v1_error: ${count} message(s).`);
