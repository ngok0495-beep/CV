CREATE TABLE user_profiles (
    id BIGINT PRIMARY KEY,
    email VARCHAR(320) NOT NULL,
    phone VARCHAR(30),
    address VARCHAR(300),
    full_name VARCHAR(200) NOT NULL,
    role VARCHAR(30) NOT NULL DEFAULT 'USER',
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    CONSTRAINT user_profiles_name_nonempty CHECK (length(trim(full_name)) > 0),
    CONSTRAINT user_profiles_role_check CHECK (role IN ('ADMIN', 'USER', 'DRIVER', 'EMPLOYEE'))
);
CREATE UNIQUE INDEX user_profiles_email_unique ON user_profiles (lower(email));
