BEGIN;
DO $$
DECLARE
    first_assignment BIGINT;
    second_assignment BIGINT;
    vehicle_blocked BOOLEAN := false;
    driver_blocked BOOLEAN := false;
BEGIN
    INSERT INTO trip_assignments(trip_id,operator_id,vehicle_id,driver_id,starts_at,ends_at,idempotency_key,request_hash)
    VALUES (900000000001,1,900000000001,900000000001,now()+interval '30 days',now()+interval '31 days',gen_random_uuid(),repeat('a',64))
    RETURNING id INTO first_assignment;
    INSERT INTO trip_assignments(trip_id,operator_id,vehicle_id,driver_id,starts_at,ends_at,idempotency_key,request_hash)
    VALUES (900000000002,1,900000000002,900000000002,now()+interval '30 days',now()+interval '31 days',gen_random_uuid(),repeat('b',64))
    RETURNING id INTO second_assignment;

    INSERT INTO resource_reservations(assignment_id,resource_type,resource_id,starts_at,ends_at)
    VALUES (first_assignment,'VEHICLE',900000000001,now()+interval '30 days',now()+interval '31 days');
    BEGIN
        INSERT INTO resource_reservations(assignment_id,resource_type,resource_id,starts_at,ends_at)
        VALUES (second_assignment,'VEHICLE',900000000001,now()+interval '30 days 1 hour',now()+interval '31 days 1 hour');
    EXCEPTION WHEN exclusion_violation THEN vehicle_blocked := true;
    END;
    IF NOT vehicle_blocked THEN RAISE EXCEPTION 'Overlapping vehicle reservation was accepted'; END IF;

    INSERT INTO resource_reservations(assignment_id,resource_type,resource_id,starts_at,ends_at)
    VALUES (first_assignment,'DRIVER',900000000001,now()+interval '30 days',now()+interval '31 days');
    BEGIN
        INSERT INTO resource_reservations(assignment_id,resource_type,resource_id,starts_at,ends_at)
        VALUES (second_assignment,'DRIVER',900000000001,now()+interval '30 days 1 hour',now()+interval '31 days 1 hour');
    EXCEPTION WHEN exclusion_violation THEN driver_blocked := true;
    END;
    IF NOT driver_blocked THEN RAISE EXCEPTION 'Overlapping driver reservation was accepted'; END IF;
END $$;
ROLLBACK;
