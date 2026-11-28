CREATE TABLE m5_requirements_confirmation_candidate (
  project_id CHAR(36) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  revision_id CHAR(36) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  confirmation_id CHAR(36) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
  revision_number BIGINT NOT NULL,
  snapshot_sha256 CHAR(64) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
  confirmed_actor_id CHAR(36) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  confirmed_auth_version BIGINT NOT NULL,
  confirmed_at_utc DATETIME(6) NOT NULL,
  revoked_at_utc DATETIME(6) NULL,
  revoked_actor_id CHAR(36) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NULL,
  revoke_operation_id CHAR(36) CHARACTER SET ascii COLLATE ascii_bin NULL,
  PRIMARY KEY (project_id, revision_id),
  UNIQUE KEY uq_m5_confirmation_id (confirmation_id),
  UNIQUE KEY uq_m5_revoke_operation (revoke_operation_id),
  KEY ix_m5_confirmation_actor (confirmed_actor_id),
  KEY ix_m5_revocation_actor (revoked_actor_id),
  CONSTRAINT fk_m5_confirmation_revision FOREIGN KEY (project_id, revision_id)
    REFERENCES requirement_revisions (project_id, id) ON DELETE RESTRICT,
  CONSTRAINT fk_m5_confirmation_actor FOREIGN KEY (confirmed_actor_id)
    REFERENCES users (id) ON DELETE RESTRICT,
  CONSTRAINT fk_m5_revocation_actor FOREIGN KEY (revoked_actor_id)
    REFERENCES users (id) ON DELETE RESTRICT,
  CHECK (revision_number > 0 AND confirmed_auth_version > 0),
  CHECK ((revoked_at_utc IS NULL AND revoked_actor_id IS NULL AND revoke_operation_id IS NULL)
      OR (revoked_at_utc IS NOT NULL AND revoked_actor_id IS NOT NULL AND revoke_operation_id IS NOT NULL AND revoked_at_utc >= confirmed_at_utc))
) ENGINE=InnoDB;
