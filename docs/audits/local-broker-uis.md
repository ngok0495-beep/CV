# Local RabbitMQ and Redis web interfaces

Date: 2026-12-26. These inspection UIs run only on the local machine. No production deployment.

From the repository root, after Docker Desktop starts:

```powershell
docker compose --env-file .env.demo -f compose.demo.yml -f compose.tools.yml up -d rabbitmq redisinsight
```

- RabbitMQ Management: `http://127.0.0.1:15673/`. Enter the **values after `=`** on the `RABBITMQ_USER=` and `RABBITMQ_PASSWORD=` lines in the ignored `.env.demo` file; do not type those variable names literally. The current local username is `bus_demo`. Host port 15673 is used because port 15672 is already occupied by a Windows Erlang process on this machine. Open **Queues and Streams** to see the five `*-integration-v1` queues and consumer/message counts.
- Redis Insight: `http://127.0.0.1:5540/`. The local connection is named **BusBooking demo** and points to `redis:6379` inside Docker. If the UI asks for its terms, review them in the browser. Open **Browser** to inspect current cache keys. Seat locks are short lived and may disappear before the page refreshes.

The `compose.tools.yml` override publishes only the two HTTP UIs on `127.0.0.1`; the raw Redis and RabbitMQ protocol ports remain private. The RabbitMQ volume is preserved. Redis Insight's saved connection lives in its container and can be recreated through the UI if the container is replaced.

Verified locally: RabbitMQ UI HTTP 200 and five queues with one consumer each; Redis Insight UI HTTP 200, health status `up`, and a successful connection test to Redis. The main BusBooking web also remained available at `http://127.0.0.1:8080/`.
