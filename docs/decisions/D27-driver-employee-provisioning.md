# D27: Driver and Employee ownership and provisioning

Status: Phase 7 implementation; acceptance depends on CI.

Auth owns staff credentials, roles and active status. Driver owns driver profiles and verified driving licenses in `driver_db`. Employee owns employee profiles and shifts in `employee_db`. Each service uses its own PostgreSQL role. An Admin creates a staff account in Auth; the account and `account.provisioned` outbox event commit in one transaction. Existing staff accounts receive an idempotent startup backfill. Driver and Employee apply events through transactional inboxes, using event time to reject older account status updates. No operator is inferred from email or role.

An active Admin explicitly binds a profile to an active Catalog operator. Driver checks Catalog through private gRPC; Employee checks the private Catalog API. Driver eligibility requires an active Auth account, assigned operator and unexpired license. Employee shifts require the same operator as the employee profile; PostgreSQL excludes overlapping planned or active shifts. Employee routes read only the authenticated employee's own shifts and current operator. Every staff and Admin route checks both JWT role and the live Auth session, so disabling a staff account blocks old tokens immediately. The Auth outbox status event also updates local eligibility after delivery.

The private Driver eligibility endpoint uses the internal API key and is reserved for Phase 8 Dispatch. Phase 8 must add assignment time and availability checks before using it for dispatch decisions. Neither service may write Auth or Catalog tables. Outbox replay is safe after temporary service outage. Existing databases and volumes remain intact.
