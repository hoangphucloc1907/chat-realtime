// Generated from docs/03-design/contracts by scripts/generate-api-types.mjs. Do not edit.

/** A type of the contract by its name, e.g. Schema<'Message'>. */
export type Schema<Name extends keyof Schemas> = Schemas[Name];

export interface paths {
  "/v1/auth/register": {
    /** Register with email, or ask for another verification email (FR-001, FR-002) */
    "post": {
      "parameters": {
        "query"?: never;
        "header"?: {
          /** UUIDv4/v7 recommended. Repeating the same key with the same body returns the first result; a different body returns 422 (api-guidelines §6). Only visible ASCII characters without spaces; where the key is used, another one returns 400 `idempotency_key_invalid`. */
          "Idempotency-Key"?: string;
        };
        "path"?: never;
        "cookie"?: never;
      };
      "requestBody": {
        "content": {
          "application/json": {
            "email": string;
            "locale": Schemas["Locale"];
          };
        };
      };
      "responses": {
        /** Always returns 202 even if the email already exists (prevents account enumeration). An address without a verified account receives a link, at most 5 per hour; beyond that the answer stays the same and nothing is sent. The owner of a verified account is told that somebody tried to register. The body is empty in every case, so `Idempotency-Key` changes nothing here: a repeated request creates no second account, but sends another email. */
        202: {
          "content"?: never;
        };
        /** Invalid input */
        400: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Registration is switched off (flag `accounts.registration`) */
        404: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Size limit exceeded (BR-009, BR-012) */
        413: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** The body is not JSON, or a file has a type that is not allowed or does not match its content */
        415: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Rate limit exceeded (BR-025) */
        429: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
      };
    };
  };
  "/v1/auth/verify-email": {
    /** Complete the registration with the token from the link (FR-002, FR-006) */
    "post": {
      "parameters": {
        "query"?: never;
        "header"?: never;
        "path"?: never;
        "cookie"?: never;
      };
      "requestBody": {
        "content": {
          "application/json": {
            "token": string;
            "password": string;
            /** The same rule as in `PATCH /v1/me` */
            "display_name": string;
            /** BR-001 */
            "username": string;
          };
        };
      };
      "responses": {
        /** The account is active; sign in with the new password */
        204: {
          "content"?: never;
        };
        /** Invalid input */
        400: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** The username is taken, or held for its previous owner (`code` is `username.taken`); only somebody with a valid token learns this */
        409: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Verification/reset token unknown, expired or already used (not distinguished) */
        410: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Size limit exceeded (BR-009, BR-012) */
        413: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** The body is not JSON, or a file has a type that is not allowed or does not match its content */
        415: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Password does not satisfy BR-002; `code` is `password.too_short`, `password.too_long` or `password.breached` */
        422: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Rate limit exceeded (BR-025) */
        429: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Dependency temporarily failing (e.g. hook timeout); may be retried */
        503: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
      };
    };
  };
  "/v1/auth/verify-email/check": {
    /** Check the token of a verification link without using it up (FR-002) */
    "post": {
      "parameters": {
        "query"?: never;
        "header"?: never;
        "path"?: never;
        "cookie"?: never;
      };
      "requestBody": {
        "content": {
          "application/json": {
            "token": string;
          };
        };
      };
      "responses": {
        /** The link can be used now */
        200: {
          "content": {
            "application/json": {
              "email": string;
            };
          };
        };
        /** Invalid input */
        400: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Verification/reset token unknown, expired or already used (not distinguished) */
        410: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Size limit exceeded (BR-009, BR-012) */
        413: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** The body is not JSON, or a file has a type that is not allowed or does not match its content */
        415: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Rate limit exceeded (BR-025) */
        429: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
      };
    };
  };
  "/v1/auth/login": {
    /** Sign in, creating a session for the device (FR-003) */
    "post": {
      "parameters": {
        "query"?: never;
        "header"?: never;
        "path"?: never;
        "cookie"?: never;
      };
      "requestBody": {
        "content": {
          "application/json": {
            "email": string;
            "password": string;
            "device": {
              /** Send the previous device_id of the browser if available. One that does not belong to the account is replaced; the answer has the one that counts */
              "id"?: Schemas["Uuid"];
              /** Not empty, no control characters */
              "name": string;
            };
          };
        };
      };
      "responses": {
        /** Success. Refresh token in the cookie `HttpOnly; Secure; SameSite=Strict; Path=/v1/auth` */
        200: {
          "content": {
            "application/json": Schemas["TokenResponse"];
          };
        };
        /** Invalid input */
        400: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Wrong credentials (generic message) */
        401: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Sign-in is switched off (flag `accounts.sign_in`) */
        404: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Size limit exceeded (BR-009, BR-012) */
        413: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** The body is not JSON, or a file has a type that is not allowed or does not match its content */
        415: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Rate limit exceeded (BR-025) */
        429: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Dependency temporarily failing (e.g. hook timeout); may be retried */
        503: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
      };
    };
  };
  "/v1/auth/refresh": {
    /** Rotate the refresh token, issue a new access token (ADR-0013, ADR-0030) */
    "post": {
      "parameters": {
        "query"?: never;
        "header"?: never;
        "path"?: never;
        "cookie"?: never;
      };
      "requestBody"?: never;
      "responses": {
        /** New access token; refresh cookie as for signing in, if it was replaced */
        200: {
          "content": {
            "application/json": Schemas["TokenResponse"];
          };
        };
        /** Missing or invalid token */
        401: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** The `Origin` header is missing or names another site; `code` is `origin_not_allowed` */
        403: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
      };
    };
  };
  "/v1/auth/logout": {
    /** Sign out of the current session (FR-004) */
    "post": {
      "parameters": {
        "query"?: never;
        "header"?: never;
        "path"?: never;
        "cookie"?: never;
      };
      "requestBody"?: never;
      "responses": {
        /** Session revoked, cookie deleted */
        204: {
          "content"?: never;
        };
        /** The `Origin` header is missing or names another site; `code` is `origin_not_allowed` */
        403: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
      };
    };
  };
  "/v1/auth/password/forgot": {
    /** Request a password reset (FR-005) */
    "post": {
      "parameters": {
        "query"?: never;
        "header"?: never;
        "path"?: never;
        "cookie"?: never;
      };
      "requestBody": {
        "content": {
          "application/json": {
            "email": string;
          };
        };
      };
      "responses": {
        /** The same answer after the same work, whether or not the email has an account (TH-11). Nothing is sent for an unknown, unverified or suspended account, nor beyond 5 emails per hour and account. */
        202: {
          "content"?: never;
        };
        /** Invalid input */
        400: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Requesting a reset is switched off (flag `accounts.password_reset`) */
        404: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Size limit exceeded (BR-009, BR-012) */
        413: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** The body is not JSON, or a file has a type that is not allowed or does not match its content */
        415: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Rate limit exceeded (BR-025) */
        429: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
      };
    };
  };
  "/v1/auth/password/reset": {
    /** Reset the password with a token (FR-005); revokes all sessions */
    "post": {
      "parameters": {
        "query"?: never;
        "header"?: never;
        "path"?: never;
        "cookie"?: never;
      };
      "requestBody": {
        "content": {
          "application/json": {
            "token": string;
            "new_password": string;
            /** The same as for `POST /v1/auth/login` */
            "device"?: {
              /** Send the previous device_id of the browser if available. One that does not belong to the account is replaced; the answer has the one that counts */
              "id"?: Schemas["Uuid"];
              /** Not empty, no control characters */
              "name": string;
            };
          };
        };
      };
      "responses": {
        /** Reset, for a request with `device`. Sign in with this device_id */
        200: {
          "content": {
            "application/json": {
              "device_id": Schemas["Uuid"];
            };
          };
        };
        /** Reset, for a request without `device` */
        204: {
          "content"?: never;
        };
        /** Invalid input */
        400: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Verification/reset token unknown, expired or already used (not distinguished) */
        410: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Size limit exceeded (BR-009, BR-012) */
        413: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** The body is not JSON, or a file has a type that is not allowed or does not match its content */
        415: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Password does not satisfy BR-002; `code` is `password.too_short`, `password.too_long` or `password.breached` */
        422: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Rate limit exceeded (BR-025) */
        429: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Dependency temporarily failing (e.g. hook timeout); may be retried */
        503: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
      };
    };
  };
  "/v1/auth/password/reset/check": {
    /** Check the token of a link for a new password without using it up (FR-005) */
    "post": {
      "parameters": {
        "query"?: never;
        "header"?: never;
        "path"?: never;
        "cookie"?: never;
      };
      "requestBody": {
        "content": {
          "application/json": {
            "token": string;
          };
        };
      };
      "responses": {
        /** The link can be used now */
        204: {
          "content"?: never;
        };
        /** Invalid input */
        400: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Verification/reset token unknown, expired or already used (not distinguished) */
        410: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Size limit exceeded (BR-009, BR-012) */
        413: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** The body is not JSON, or a file has a type that is not allowed or does not match its content */
        415: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Rate limit exceeded (BR-025) */
        429: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
      };
    };
  };
  "/v1/auth/password/change": {
    /** Change password (FR-009) */
    "post": {
      "parameters": {
        "query"?: never;
        "header"?: never;
        "path"?: never;
        "cookie"?: never;
      };
      "requestBody": {
        "content": {
          "application/json": {
            "current_password": string;
            "new_password": string;
            "revoke_other_sessions"?: boolean;
          };
        };
      };
      "responses": {
        /** Changed */
        204: {
          "content"?: never;
        };
        /** Invalid input */
        400: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** The current password is wrong (`code` is `auth.invalid_credentials`; do not refresh and repeat, that would count as another attempt), or the access token is missing or invalid (`unauthorized`) */
        401: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Changing the password is switched off (flag `accounts.password_change`) */
        404: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Size limit exceeded (BR-009, BR-012) */
        413: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** The body is not JSON, or a file has a type that is not allowed or does not match its content */
        415: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Password does not satisfy BR-002; `code` is `password.too_short`, `password.too_long` or `password.breached` */
        422: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Rate limit exceeded (BR-025) */
        429: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Dependency temporarily failing (e.g. hook timeout); may be retried */
        503: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
      };
    };
  };
  "/v1/me": {
    /** My profile and settings (FR-006) */
    "get": {
      "parameters": {
        "query"?: never;
        "header"?: never;
        "path"?: never;
        "cookie"?: never;
      };
      "requestBody"?: never;
      "responses": {
        /** My profile */
        200: {
          "content": {
            "application/json": Schemas["Me"];
          };
        };
        /** Missing or invalid token */
        401: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
      };
    };
    /** Update profile and settings (FR-006, FR-063, FR-082, FR-110) */
    "patch": {
      "parameters": {
        "query"?: never;
        "header"?: never;
        "path"?: never;
        "cookie"?: never;
      };
      "requestBody": {
        "content": {
          "application/merge-patch+json": {
            /** Stored in NFC, with single spaces and none around it. Invisible characters and those that control the text direction are refused with the code `invalid_format`; joined emoji are allowed, and joiners where a script needs them. The length counts code points of the stored form */
            "display_name"?: string;
            /** `null` removes the picture. Otherwise an own attachment with the purpose `avatar` that is `ready`; refused with the code `not_ready` while it is processed, `rejected` when the processing has refused it, and `not_found` for everything else, also for the file of somebody else */
            "avatar_attachment_id"?: Schemas["Uuid"] | null;
            "locale"?: Schemas["Locale"];
            "presence_hidden"?: boolean;
            "push_preview_enabled"?: boolean;
          };
        };
      };
      "responses": {
        /** The profile as it is now */
        200: {
          "content": {
            "application/json": Schemas["Me"];
          };
        };
        /** Invalid input */
        400: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Missing or invalid token */
        401: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Changing the profile is switched off (flag `accounts.profile`) */
        404: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Size limit exceeded (BR-009, BR-012) */
        413: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** The body is not JSON, or a file has a type that is not allowed or does not match its content */
        415: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Rate limit exceeded (BR-025) */
        429: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
      };
    };
  };
  "/v1/me/username": {
    /** Set or change username (BR-001) */
    "put": {
      "parameters": {
        "query"?: never;
        "header"?: never;
        "path"?: never;
        "cookie"?: never;
      };
      "requestBody": {
        "content": {
          "application/json": {
            "username": string;
          };
        };
      };
      "responses": {
        /** Set */
        200: {
          "content": {
            "application/json": Schemas["Me"];
          };
        };
        /** Invalid input */
        400: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Missing or invalid token */
        401: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Changing the profile is switched off (flag `accounts.profile`) */
        404: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Somebody else has the username, or it is held for its previous owner (not distinguished); `code` is `username.taken` */
        409: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Size limit exceeded (BR-009, BR-012) */
        413: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** The body is not JSON, or a file has a type that is not allowed or does not match its content */
        415: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** The last change is less than 30 days ago; `code` is `username.changed_recently`, and `retry_after_seconds` says how long to wait */
        422: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Rate limit exceeded (BR-025) */
        429: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
      };
    };
  };
  "/v1/me/sessions": {
    /** List sessions (FR-007) */
    "get": {
      "parameters": {
        "query"?: never;
        "header"?: never;
        "path"?: never;
        "cookie"?: never;
      };
      "requestBody"?: never;
      "responses": {
        /** Active sessions */
        200: {
          "content": {
            "application/json": {
              "items": Schemas["Session"][];
            };
          };
        };
        /** Missing or invalid token */
        401: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** The session list is switched off (flag `accounts.sessions`) */
        404: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Rate limit exceeded (BR-025) */
        429: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
      };
    };
  };
  "/v1/me/sessions/{session_id}": {
    /** Remote sign-out (FR-008) */
    "delete": {
      "parameters": {
        "query"?: never;
        "header"?: never;
        "path": {
          "session_id": Schemas["Uuid"];
        };
        "cookie"?: never;
      };
      "requestBody"?: never;
      "responses": {
        /** Revoked; the session's realtime connections are closed within ≤ 5 s */
        204: {
          "content"?: never;
        };
        /** Missing or invalid token */
        401: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Does not exist or no access (not distinguished) */
        404: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Rate limit exceeded (BR-025) */
        429: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
      };
    };
  };
  "/v1/me/sessions/revoke-others": {
    /** Sign out all other devices (FR-008) */
    "post": {
      "parameters": {
        "query"?: never;
        "header"?: never;
        "path"?: never;
        "cookie"?: never;
      };
      "requestBody"?: never;
      "responses": {
        /** All other sessions revoked; their realtime connections are closed within ≤ 5 s */
        204: {
          "content"?: never;
        };
        /** Missing or invalid token */
        401: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** The session list is switched off (flag `accounts.sessions`) */
        404: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Rate limit exceeded (BR-025) */
        429: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
      };
    };
  };
  "/v1/me/data-exports": {
    /** Request a data export (FR-010, BR-022) */
    "post": {
      "parameters": {
        "query"?: never;
        "header"?: {
          /** UUIDv4/v7 recommended. Repeating the same key with the same body returns the first result; a different body returns 422 (api-guidelines §6). Only visible ASCII characters without spaces; where the key is used, another one returns 400 `idempotency_key_invalid`. */
          "Idempotency-Key"?: string;
        };
        "path"?: never;
        "cookie"?: never;
      };
      "requestBody"?: never;
      "responses": {
        /** Queued */
        202: {
          "content": {
            "application/json": Schemas["PrivacyRequest"];
          };
        };
        /** State conflict (e.g. username already taken) */
        409: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
      };
    };
  };
  "/v1/me/data-exports/{request_id}": {
    "get": {
      "parameters": {
        "query"?: never;
        "header"?: never;
        "path": {
          "request_id": Schemas["Uuid"];
        };
        "cookie"?: never;
      };
      "requestBody"?: never;
      "responses": {
        /** Status; includes `download_url` (valid for 7 days) when done */
        200: {
          "content": {
            "application/json": Schemas["PrivacyRequest"];
          };
        };
        /** Does not exist or no access (not distinguished) */
        404: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
      };
    };
  };
  "/v1/me/deletion": {
    /** Request account deletion, 30-day grace period (FR-011, BR-021) */
    "post": {
      "parameters": {
        "query"?: never;
        "header"?: never;
        "path"?: never;
        "cookie"?: never;
      };
      "requestBody": {
        "content": {
          "application/json": {
            "password": string;
          };
        };
      };
      "responses": {
        /** Now in pending_deletion; all sessions revoked */
        202: {
          "content": {
            "application/json": Schemas["PrivacyRequest"];
          };
        };
        /** Wrong credentials (generic message) */
        401: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
      };
    };
    /** Cancel the deletion request during the grace period */
    "delete": {
      "parameters": {
        "query"?: never;
        "header"?: never;
        "path"?: never;
        "cookie"?: never;
      };
      "requestBody"?: never;
      "responses": {
        /** Cancelled */
        204: {
          "content"?: never;
        };
        /** Does not exist or no access (not distinguished) */
        404: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
      };
    };
  };
  "/v1/me/blocks": {
    /** People I have blocked (FR-090) */
    "get": {
      "parameters": {
        "query"?: never;
        "header"?: never;
        "path"?: never;
        "cookie"?: never;
      };
      "requestBody"?: never;
      "responses": {
        /** People I have blocked */
        200: {
          "content": {
            "application/json": {
              "items": Schemas["UserPublic"][];
            };
          };
        };
      };
    };
  };
  "/v1/me/blocks/{user_id}": {
    /** Block a user (FR-090); idempotent */
    "put": {
      "parameters": {
        "query"?: never;
        "header"?: never;
        "path": {
          "user_id": Schemas["Uuid"];
        };
        "cookie"?: never;
      };
      "requestBody"?: never;
      "responses": {
        /** Blocked */
        204: {
          "content"?: never;
        };
        /** Does not exist or no access (not distinguished) */
        404: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
      };
    };
    /** Unblock a user (FR-090); idempotent */
    "delete": {
      "parameters": {
        "query"?: never;
        "header"?: never;
        "path": {
          "user_id": Schemas["Uuid"];
        };
        "cookie"?: never;
      };
      "requestBody"?: never;
      "responses": {
        /** Unblocked */
        204: {
          "content"?: never;
        };
      };
    };
  };
  "/v1/users/lookup": {
    /** Find a user by exact username (FR-020); 30 times/minute */
    "get": {
      "parameters": {
        "query": {
          "username": string;
        };
        "header"?: never;
        "path"?: never;
        "cookie"?: never;
      };
      "requestBody"?: never;
      "responses": {
        /** Found */
        200: {
          "content": {
            "application/json": Schemas["UserPublic"];
          };
        };
        /** Invalid input */
        400: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Missing or invalid token */
        401: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Does not exist or no access (not distinguished) */
        404: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Rate limit exceeded (BR-025) */
        429: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
      };
    };
  };
  "/v1/realtime/tickets": {
    /** Get a single-use ticket, valid for 30 s, to open the WebSocket (ADR-0013) */
    "post": {
      "parameters": {
        "query"?: never;
        "header"?: never;
        "path"?: never;
        "cookie"?: never;
      };
      "requestBody"?: never;
      "responses": {
        /** Ticket */
        201: {
          "content": {
            "application/json": {
              "ticket": string;
              /** Full WebSocket URL, e.g. wss://host/rt/v1 */
              "url": string;
              "expires_at": Schemas["Timestamp"];
            };
          };
        };
        /** Missing or invalid token */
        401: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Does not exist or no access (not distinguished) */
        404: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Rate limit exceeded (BR-025) */
        429: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Dependency temporarily failing (e.g. hook timeout); may be retried */
        503: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
      };
    };
  };
  "/v1/sync/inbox": {
    /** Conversation list by latest activity, with conversation heads (FR-027, FR-072, ADR-0009) */
    "get": {
      "parameters": {
        "query"?: {
          "cursor"?: Schemas["Cursor"];
          "limit"?: number;
          "filter"?: "main" | "archived" | "requests";
        };
        "header"?: never;
        "path"?: never;
        "cookie"?: never;
      };
      "requestBody"?: never;
      "responses": {
        /** One page; pinned conversations come first on the first page */
        200: {
          "content": {
            "application/json": {
              "items": Schemas["ConversationSummary"][];
              "next_cursor"?: Schemas["Cursor"] | null;
              "server_time"?: Schemas["Timestamp"];
              /** Same as hello_ok.data_epoch; clients without a WebSocket use this value (RB-07) */
              "data_epoch"?: number;
            };
          };
        };
        /** Invalid input */
        400: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Missing or invalid token */
        401: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Rate limit exceeded (BR-025) */
        429: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
      };
    };
  };
  "/v1/conversations/direct": {
    /** Open or create a 1-1 conversation (FR-021, INV-14) */
    "post": {
      "parameters": {
        "query"?: never;
        "header"?: never;
        "path"?: never;
        "cookie"?: never;
      };
      "requestBody": {
        "content": {
          "application/json": {
            "user_id": Schemas["Uuid"];
          };
        };
      };
      "responses": {
        /** Already exists */
        200: {
          "content": {
            "application/json": Schemas["ConversationSummary"];
          };
        };
        /** Created */
        201: {
          "content": {
            "application/json": Schemas["ConversationSummary"];
          };
        };
        /** Invalid input */
        400: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Missing or invalid token */
        401: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Does not exist or no access (not distinguished) */
        404: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Size limit exceeded (BR-009, BR-012) */
        413: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** The body is not JSON, or a file has a type that is not allowed or does not match its content */
        415: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Business rule violation (code tells which BR) */
        422: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Rate limit exceeded (BR-025) */
        429: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
      };
    };
  };
  "/v1/conversations/groups": {
    /** Create a group (FR-022) */
    "post": {
      "parameters": {
        "query"?: never;
        "header"?: {
          /** UUIDv4/v7 recommended. Repeating the same key with the same body returns the first result; a different body returns 422 (api-guidelines §6). Only visible ASCII characters without spaces; where the key is used, another one returns 400 `idempotency_key_invalid`. */
          "Idempotency-Key"?: string;
        };
        "path"?: never;
        "cookie"?: never;
      };
      "requestBody": {
        "content": {
          "application/json": {
            "title": string;
            "member_ids": Schemas["Uuid"][];
          };
        };
      };
      "responses": {
        /** Created */
        201: {
          "content": {
            "application/json": Schemas["ConversationSummary"];
          };
        };
        /** Invalid input */
        400: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Missing or invalid token */
        401: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** A request with the same Idempotency-Key is being processed (`request_in_progress`); try again */
        409: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Size limit exceeded (BR-009, BR-012) */
        413: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** The body is not JSON, or a file has a type that is not allowed or does not match its content */
        415: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Business rule violation (code tells which BR) */
        422: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Rate limit exceeded (BR-025) */
        429: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Dependency temporarily failing (e.g. hook timeout); may be retried */
        503: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
      };
    };
  };
  "/v1/conversations/{conversation_id}": {
    "get": {
      "parameters": {
        "query"?: never;
        "header"?: never;
        "path": {
          "conversation_id": Schemas["Uuid"];
        };
        "cookie"?: never;
      };
      "requestBody"?: never;
      "responses": {
        /** Conversation */
        200: {
          "content": {
            "application/json": Schemas["ConversationSummary"];
          };
        };
        /** Does not exist or no access (not distinguished) */
        404: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
      };
    };
    /** Update the group name or image (FR-026); owner/admin */
    "patch": {
      "parameters": {
        "query"?: never;
        "header"?: never;
        "path": {
          "conversation_id": Schemas["Uuid"];
        };
        "cookie"?: never;
      };
      "requestBody": {
        "content": {
          "application/merge-patch+json": {
            "title"?: string;
            "avatar_attachment_id"?: Schemas["Uuid"] | null;
          };
        };
      };
      "responses": {
        /** Updated */
        200: {
          "content": {
            "application/json": Schemas["ConversationSummary"];
          };
        };
        /** A member, but without a sufficient role for the operation */
        403: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Does not exist or no access (not distinguished) */
        404: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
      };
    };
  };
  "/v1/conversations/{conversation_id}/me": {
    /** Mute, pin, archive (FR-028–030) */
    "patch": {
      "parameters": {
        "query"?: never;
        "header"?: never;
        "path": {
          "conversation_id": Schemas["Uuid"];
        };
        "cookie"?: never;
      };
      "requestBody": {
        "content": {
          "application/merge-patch+json": {
            /** `infinity`: until turned on again; `null`: no longer muted */
            "muted_until"?: Schemas["Timestamp"] | "infinity" | null;
            /** For so long from now, by the clock of the server: right also when the clock of the device is wrong. Not together with `muted_until` */
            "muted_for_seconds"?: number;
            "pinned"?: boolean;
            "archived"?: boolean;
          };
        };
      };
      "responses": {
        /** Updated; my devices receive conversation.updated */
        200: {
          "content": {
            "application/json": Schemas["ConversationSummary"];
          };
        };
        /** Invalid input */
        400: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Missing or invalid token */
        401: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Not a current member, or muting is switched off (flag `conversations.mute`) */
        404: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Size limit exceeded (BR-009, BR-012) */
        413: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** The body is not JSON, or a file has a type that is not allowed or does not match its content */
        415: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** `conversation.setting_not_available`: pinning and archiving come with STORY-0207 */
        422: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Rate limit exceeded (BR-025) */
        429: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
      };
    };
  };
  "/v1/conversations/{conversation_id}/request": {
    /** Accept or decline a message request (FR-031) */
    "post": {
      "parameters": {
        "query"?: never;
        "header"?: never;
        "path": {
          "conversation_id": Schemas["Uuid"];
        };
        "cookie"?: never;
      };
      "requestBody": {
        "content": {
          "application/json": {
            "action": "accept" | "decline";
          };
        };
      };
      "responses": {
        /** Processed */
        204: {
          "content"?: never;
        };
        /** Does not exist or no access (not distinguished) */
        404: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
      };
    };
  };
  "/v1/conversations/{conversation_id}/read": {
    /** Report delivered/read over REST when there is no WebSocket (ADR-0010) */
    "post": {
      "parameters": {
        "query"?: never;
        "header"?: never;
        "path": {
          "conversation_id": Schemas["Uuid"];
        };
        "cookie"?: never;
      };
      "requestBody": {
        "content": {
          "application/json": {
            "delivered_seq"?: Schemas["Seq"];
            "read_seq"?: Schemas["Seq"];
          };
        };
      };
      "responses": {
        /** Accepted; applied asynchronously and only increases */
        202: {
          "content"?: never;
        };
        /** Invalid input */
        400: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Missing or invalid token */
        401: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Does not exist or no access (not distinguished) */
        404: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Rate limit exceeded (BR-025) */
        429: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Dependency temporarily failing (e.g. hook timeout); may be retried */
        503: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
      };
    };
  };
  "/v1/conversations/{conversation_id}/receipts": {
    /** What the others have received and read (FR-060, BR-015); current members only */
    "get": {
      "parameters": {
        "query"?: never;
        "header"?: never;
        "path": {
          "conversation_id": Schemas["Uuid"];
        };
        "cookie"?: never;
      };
      "requestBody"?: never;
      "responses": {
        /** The receipts at this moment */
        200: {
          "content": {
            "application/json": Schemas["ConversationReceipts"];
          };
        };
        /** Missing or invalid token */
        401: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Does not exist or no access (not distinguished) */
        404: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Rate limit exceeded (BR-025) */
        429: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
      };
    };
  };
  "/v1/conversations/{conversation_id}/members": {
    /** Current members with their names (FR-024, FR-025); current members only */
    "get": {
      "parameters": {
        "query"?: {
          "cursor"?: Schemas["Cursor"];
          "limit"?: number;
        };
        "header"?: never;
        "path": {
          "conversation_id": Schemas["Uuid"];
        };
        "cookie"?: never;
      };
      "requestBody"?: never;
      "responses": {
        /** Current members of the conversation */
        200: {
          "content": {
            "application/json": {
              "items": Schemas["Member"][];
              "next_cursor"?: Schemas["Cursor"] | null;
            };
          };
        };
        /** Invalid input */
        400: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Missing or invalid token */
        401: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Does not exist or no access (not distinguished) */
        404: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Rate limit exceeded (BR-025) */
        429: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
      };
    };
    /** Add members (FR-023); owner/admin */
    "post": {
      "parameters": {
        "query"?: never;
        "header"?: {
          /** UUIDv4/v7 recommended. Repeating the same key with the same body returns the first result; a different body returns 422 (api-guidelines §6). Only visible ASCII characters without spaces; where the key is used, another one returns 400 `idempotency_key_invalid`. */
          "Idempotency-Key"?: string;
        };
        "path": {
          "conversation_id": Schemas["Uuid"];
        };
        "cookie"?: never;
      };
      "requestBody": {
        "content": {
          "application/json": {
            "user_ids": Schemas["Uuid"][];
          };
        };
      };
      "responses": {
        /** Result per person */
        200: {
          "content": {
            "application/json": {
              "added": Schemas["Uuid"][];
              "rejected": ({
                "user_id"?: Schemas["Uuid"];
                "reason"?: "cannot_add" | "already_member";
              })[];
            };
          };
        };
        /** Invalid input */
        400: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Missing or invalid token */
        401: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** A member, but without a sufficient role for the operation */
        403: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Does not exist or no access (not distinguished) */
        404: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** A request with the same Idempotency-Key is being processed (`request_in_progress`); try again */
        409: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Size limit exceeded (BR-009, BR-012) */
        413: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** The body is not JSON, or a file has a type that is not allowed or does not match its content */
        415: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Business rule violation (code tells which BR) */
        422: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Rate limit exceeded (BR-025) */
        429: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Dependency temporarily failing (e.g. hook timeout); may be retried */
        503: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
      };
    };
  };
  "/v1/conversations/{conversation_id}/members/{user_id}": {
    /** Change role (FR-025); owner only; role=owner means transferring ownership */
    "patch": {
      "parameters": {
        "query"?: never;
        "header"?: never;
        "path": {
          "conversation_id": Schemas["Uuid"];
          "user_id": Schemas["Uuid"];
        };
        "cookie"?: never;
      };
      "requestBody": {
        "content": {
          "application/json": {
            "role": Schemas["Role"];
          };
        };
      };
      "responses": {
        /** Changed, or the role already */
        200: {
          "content": {
            "application/json": Schemas["Member"];
          };
        };
        /** Invalid input */
        400: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Missing or invalid token */
        401: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** A member, but without a sufficient role for the operation */
        403: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Does not exist or no access (not distinguished) */
        404: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Size limit exceeded (BR-009, BR-012) */
        413: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** The body is not JSON, or a file has a type that is not allowed or does not match its content */
        415: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Business rule violation (code tells which BR) */
        422: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Rate limit exceeded (BR-025) */
        429: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Dependency temporarily failing (e.g. hook timeout); may be retried */
        503: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
      };
    };
    /** Remove a member, or leave the group if user_id is me (FR-024) */
    "delete": {
      "parameters": {
        "query"?: never;
        "header"?: never;
        "path": {
          "conversation_id": Schemas["Uuid"];
          "user_id": Schemas["Uuid"];
        };
        "cookie"?: never;
      };
      "requestBody"?: never;
      "responses": {
        /** Removed/left, or not a member any more */
        204: {
          "content"?: never;
        };
        /** Missing or invalid token */
        401: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** A member, but without a sufficient role for the operation */
        403: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Does not exist or no access (not distinguished) */
        404: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Business rule violation (code tells which BR) */
        422: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Rate limit exceeded (BR-025) */
        429: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Dependency temporarily failing (e.g. hook timeout); may be retried */
        503: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
      };
    };
  };
  "/v1/conversations/{conversation_id}/messages": {
    /** Send a message (FR-040, 043, 044, 045); the response is the ACK after durable storage (ADR-0008) */
    "post": {
      "parameters": {
        "query"?: never;
        "header"?: never;
        "path": {
          "conversation_id": Schemas["Uuid"];
        };
        "cookie"?: never;
      };
      "requestBody": {
        "content": {
          "application/json": Schemas["MessageDraft"];
        };
      };
      "responses": {
        /** Duplicate client_msg_id; returns the message stored the first time */
        200: {
          "content": {
            "application/json": Schemas["Message"];
          };
        };
        /** Stored; has a seq */
        201: {
          "content": {
            "application/json": Schemas["Message"];
          };
        };
        /** Invalid input */
        400: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Missing or invalid token */
        401: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Does not exist or no access (not distinguished) */
        404: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Size limit exceeded (BR-009, BR-012) */
        413: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** The body is not JSON, or a file has a type that is not allowed or does not match its content */
        415: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Business rule violation (code tells which BR) */
        422: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Rate limit exceeded (BR-025) */
        429: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Dependency temporarily failing (e.g. hook timeout); may be retried */
        503: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
      };
    };
    /** History by seq (FR-042, FR-072); exactly one of after_seq, before_seq, around_seq */
    "get": {
      "parameters": {
        "query"?: {
          "after_seq"?: Schemas["Seq"];
          "before_seq"?: Schemas["Seq"];
          "around_seq"?: Schemas["Seq"];
          "limit"?: number;
        };
        "header"?: never;
        "path": {
          "conversation_id": Schemas["Uuid"];
        };
        "cookie"?: never;
      };
      "requestBody"?: never;
      "responses": {
        /** Messages in ascending seq order, only within the read window (BR-008) */
        200: {
          "content": {
            "application/json": {
              "items": Schemas["Message"][];
              "has_more_before": boolean;
              "has_more_after": boolean;
              /** Absent for a former member, who does not see how the conversation goes on (BR-008) */
              "head"?: Schemas["Head"];
            };
          };
        };
        /** Invalid input */
        400: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Missing or invalid token */
        401: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Does not exist or no access (not distinguished) */
        404: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
      };
    };
  };
  "/v1/conversations/{conversation_id}/changes": {
    /** Messages edited, recalled or with changed reactions after a mod_seq (ADR-0009) */
    "get": {
      "parameters": {
        "query": {
          "after_mod_seq": Schemas["Seq"];
          "limit"?: number;
        };
        "header"?: never;
        "path": {
          "conversation_id": Schemas["Uuid"];
        };
        "cookie"?: never;
      };
      "requestBody"?: never;
      "responses": {
        /** Current state of the changed messages, ordered by mod_seq */
        200: {
          "content": {
            "application/json": {
              "items": Schemas["Message"][];
              "has_more": boolean;
            };
          };
        };
        /** Invalid input */
        400: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Missing or invalid token */
        401: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Does not exist or no access (not distinguished) */
        404: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Rate limit exceeded (BR-025) */
        429: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
      };
    };
  };
  "/v1/conversations/{conversation_id}/messages/{message_id}": {
    "get": {
      "parameters": {
        "query"?: never;
        "header"?: never;
        "path": {
          "conversation_id": Schemas["Uuid"];
          "message_id": Schemas["Uuid"];
        };
        "cookie"?: never;
      };
      "requestBody"?: never;
      "responses": {
        /** Tin */
        200: {
          "content": {
            "application/json": Schemas["Message"];
          };
        };
        /** Does not exist or no access (not distinguished) */
        404: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
      };
    };
    /** Edit a text message within 15 minutes (FR-047, BR-010) */
    "patch": {
      "parameters": {
        "query"?: never;
        "header"?: never;
        "path": {
          "conversation_id": Schemas["Uuid"];
          "message_id": Schemas["Uuid"];
        };
        "cookie"?: never;
      };
      "requestBody": {
        "content": {
          "application/json": {
            "content": Schemas["TextBlock"][];
          };
        };
      };
      "responses": {
        /** Edited; new mod_seq */
        200: {
          "content": {
            "application/json": Schemas["Message"];
          };
        };
        /** A member, but without a sufficient role for the operation */
        403: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Does not exist or no access (not distinguished) */
        404: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Business rule violation (code tells which BR) */
        422: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
      };
    };
  };
  "/v1/conversations/{conversation_id}/messages/{message_id}/recall": {
    /** Recall a message (FR-048, BR-011); idempotent */
    "post": {
      "parameters": {
        "query"?: never;
        "header"?: never;
        "path": {
          "conversation_id": Schemas["Uuid"];
          "message_id": Schemas["Uuid"];
        };
        "cookie"?: never;
      };
      "requestBody"?: never;
      "responses": {
        /** The message as a tombstone */
        200: {
          "content": {
            "application/json": Schemas["Message"];
          };
        };
        /** A member, but without a sufficient role for the operation */
        403: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Does not exist or no access (not distinguished) */
        404: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Business rule violation (code tells which BR) */
        422: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
      };
    };
  };
  "/v1/conversations/{conversation_id}/messages/{message_id}/reactions": {
    /** Who has reacted with what (FR-065); current members only */
    "get": {
      "parameters": {
        "query"?: {
          /** Only this emoji */
          "emoji"?: string;
          "cursor"?: Schemas["Cursor"];
          "limit"?: number;
        };
        "header"?: never;
        "path": {
          "conversation_id": Schemas["Uuid"];
          "message_id": Schemas["Uuid"];
        };
        "cookie"?: never;
      };
      "requestBody"?: never;
      "responses": {
        /** Reactions of the message */
        200: {
          "content": {
            "application/json": {
              "items": {
                "user_id": Schemas["Uuid"];
                "emoji": string;
              }[];
              "next_cursor"?: Schemas["Cursor"] | null;
            };
          };
        };
        /** Invalid input */
        400: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Missing or invalid token */
        401: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Does not exist or no access (not distinguished) */
        404: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Rate limit exceeded (BR-025) */
        429: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
      };
    };
  };
  "/v1/conversations/{conversation_id}/messages/{message_id}/reactions/{emoji}": {
    /** Add a reaction (FR-046); idempotent */
    "put": {
      "parameters": {
        "query"?: never;
        "header"?: never;
        "path": {
          "conversation_id": Schemas["Uuid"];
          "message_id": Schemas["Uuid"];
          /** Percent-encoded emoji */
          "emoji": string;
        };
        "cookie"?: never;
      };
      "requestBody"?: never;
      "responses": {
        /** Added */
        204: {
          "content"?: never;
        };
        /** Does not exist or no access (not distinguished) */
        404: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Business rule violation (code tells which BR) */
        422: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
      };
    };
    "delete": {
      "parameters": {
        "query"?: never;
        "header"?: never;
        "path": {
          "conversation_id": Schemas["Uuid"];
          "message_id": Schemas["Uuid"];
          /** Percent-encoded emoji */
          "emoji": string;
        };
        "cookie"?: never;
      };
      "requestBody"?: never;
      "responses": {
        /** Removed */
        204: {
          "content"?: never;
        };
      };
    };
  };
  "/v1/conversations/{conversation_id}/messages/{message_id}/receipts": {
    /** Who has received and who has read (FR-061); groups > 50 people get counts only */
    "get": {
      "parameters": {
        "query"?: never;
        "header"?: never;
        "path": {
          "conversation_id": Schemas["Uuid"];
          "message_id": Schemas["Uuid"];
        };
        "cookie"?: never;
      };
      "requestBody"?: never;
      "responses": {
        /** The receipts at this moment */
        200: {
          "content": {
            "application/json": {
              "delivered_count": number;
              "read_count": number;
              /** By user ID; missing in a group of more than 50 people */
              "delivered_user_ids"?: Schemas["Uuid"][];
              /** By user ID; missing in a group of more than 50 people */
              "read_user_ids"?: Schemas["Uuid"][];
            };
          };
        };
        /** Missing or invalid token */
        401: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Does not exist or no access (not distinguished) */
        404: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Rate limit exceeded (BR-025) */
        429: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
      };
    };
  };
  "/v1/attachments": {
    /** Request an upload; returns a presigned POST (ADR-0012) */
    "post": {
      "parameters": {
        "query"?: never;
        "header"?: {
          /** UUIDv4/v7 recommended. Repeating the same key with the same body returns the first result; a different body returns 422 (api-guidelines §6). Only visible ASCII characters without spaces; where the key is used, another one returns 400 `idempotency_key_invalid`. */
          "Idempotency-Key"?: string;
        };
        "path"?: never;
        "cookie"?: never;
      };
      "requestBody": {
        "content": {
          "application/json": {
            "name": string;
            "size_bytes": number;
            "mime": string;
            "purpose": "message" | "avatar" | "group_avatar";
          };
        };
      };
      "responses": {
        /** Pending record and upload form */
        201: {
          "content": {
            "application/json": {
              "attachment": Schemas["AttachmentInfo"];
              "upload": {
                "url": string;
                "fields": Record<string, string>;
                "expires_at": Schemas["Timestamp"];
              };
            };
          };
        };
        /** Invalid input */
        400: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Missing or invalid token */
        401: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Does not exist or no access (not distinguished) */
        404: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** State conflict (e.g. username already taken) */
        409: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Size limit exceeded (BR-009, BR-012) */
        413: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** The body is not JSON, or a file has a type that is not allowed or does not match its content */
        415: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Business rule violation (code tells which BR) */
        422: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Rate limit exceeded (BR-025) */
        429: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
      };
    };
  };
  "/v1/attachments/{attachment_id}/complete": {
    /** Report upload completion; the server checks size and magic bytes */
    "post": {
      "parameters": {
        "query"?: never;
        "header"?: never;
        "path": {
          "attachment_id": Schemas["Uuid"];
        };
        "cookie"?: never;
      };
      "requestBody"?: never;
      "responses": {
        /** uploaded */
        200: {
          "content": {
            "application/json": Schemas["AttachmentInfo"];
          };
        };
        /** Missing or invalid token */
        401: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Does not exist or no access (not distinguished) */
        404: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** The body is not JSON, or a file has a type that is not allowed or does not match its content */
        415: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Business rule violation (code tells which BR) */
        422: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Dependency temporarily failing (e.g. hook timeout); may be retried */
        503: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
      };
    };
  };
  "/v1/attachments/{attachment_id}": {
    /** Information about one file */
    "get": {
      "parameters": {
        "query"?: never;
        "header"?: never;
        "path": {
          "attachment_id": Schemas["Uuid"];
        };
        "cookie"?: never;
      };
      "requestBody"?: never;
      "responses": {
        /** Attachment information */
        200: {
          "content": {
            "application/json": Schemas["AttachmentInfo"];
          };
        };
        /** Missing or invalid token */
        401: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Does not exist or no access (not distinguished) */
        404: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
      };
    };
  };
  "/v1/attachments/links": {
    /** Links to several files, each valid for 5 minutes on the file domain (FR-043, FR-044) */
    "post": {
      "parameters": {
        "query"?: never;
        "header"?: never;
        "path"?: never;
        "cookie"?: never;
      };
      "requestBody": {
        "content": {
          "application/json": {
            "items": ({
              "attachment_id": Schemas["Uuid"];
              "variant"?: "original" | "thumbnail";
              /** The browser saves a picture instead of showing it */
              "download"?: boolean;
            })[];
          };
        };
      };
      "responses": {
        /** One item for each readable file, in the order of the request */
        200: {
          "content": {
            "application/json": {
              "items": ({
                "attachment": Schemas["AttachmentInfo"];
                "variant": "original" | "thumbnail";
                "url": string | null;
                "expires_at": Schemas["Timestamp"] | null;
              })[];
            };
          };
        };
        /** Invalid input */
        400: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Missing or invalid token */
        401: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Downloads are switched off (flag `media.downloads`) */
        404: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Rate limit exceeded (BR-025) */
        429: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
      };
    };
  };
  "/v1/attachments/{attachment_id}/download": {
    /** Redirect to a presigned GET valid for 5 minutes on the file domain (FR-044) */
    "get": {
      "parameters": {
        "query"?: {
          "variant"?: "original" | "thumbnail";
        };
        "header"?: never;
        "path": {
          "attachment_id": Schemas["Uuid"];
        };
        "cookie"?: never;
      };
      "requestBody"?: never;
      "responses": {
        /** Redirect */
        302: {
          "content"?: never;
        };
        /** Invalid input */
        400: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Missing or invalid token */
        401: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Does not exist or no access (not distinguished) */
        404: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** `attachment.not_ready`: the file is still being processed, was refused, or has no such variant */
        409: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Rate limit exceeded (BR-025) */
        429: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
      };
    };
  };
  "/v1/push/vapid-public-key": {
    /** The key with which a browser subscribes (FR-080) */
    "get": {
      "parameters": {
        "query"?: never;
        "header"?: never;
        "path"?: never;
        "cookie"?: never;
      };
      "requestBody"?: never;
      "responses": {
        /** VAPID public key (base64url) */
        200: {
          "content": {
            "application/json": {
              "public_key": string;
            };
          };
        };
        /** Missing or invalid token */
        401: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** This server sends no notifications (flag `notifications.push`), so a client offers none */
        404: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
      };
    };
  };
  "/v1/push/subscriptions": {
    /** Store the Web Push subscription for the current device (FR-080); the endpoint must belong to an allowed host (INV-40) */
    "post": {
      "parameters": {
        "query"?: never;
        "header"?: never;
        "path"?: never;
        "cookie"?: never;
      };
      "requestBody": {
        "content": {
          "application/json": {
            "endpoint": string;
            "keys": {
              "p256dh": string;
              "auth": string;
            };
          };
        };
      };
      "responses": {
        /** Stored or confirmed */
        201: {
          "content": {
            "application/json": {
              "id": Schemas["Uuid"];
            };
          };
        };
        /** Invalid input */
        400: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Missing or invalid token */
        401: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** This server sends no notifications (flag `notifications.push`) */
        404: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Size limit exceeded (BR-009, BR-012) */
        413: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** The body is not JSON, or a file has a type that is not allowed or does not match its content */
        415: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** `push.endpoint_not_allowed`: the address is not `https`, names a port or a user, or its host is not a known push service */
        422: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Rate limit exceeded (BR-025) */
        429: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
      };
    };
  };
  "/v1/push/subscriptions/{subscription_id}": {
    "delete": {
      "parameters": {
        "query"?: never;
        "header"?: never;
        "path": {
          "subscription_id": Schemas["Uuid"];
        };
        "cookie"?: never;
      };
      "requestBody"?: never;
      "responses": {
        /** Deleted */
        204: {
          "content"?: never;
        };
        /** Missing or invalid token */
        401: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** The person has no such subscription; one of somebody else gets the same answer */
        404: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
      };
    };
  };
  "/v1/reports": {
    /** Report a message or user (FR-091, BR-023) */
    "post": {
      "parameters": {
        "query"?: never;
        "header"?: {
          /** UUIDv4/v7 recommended. Repeating the same key with the same body returns the first result; a different body returns 422 (api-guidelines §6). Only visible ASCII characters without spaces; where the key is used, another one returns 400 `idempotency_key_invalid`. */
          "Idempotency-Key"?: string;
        };
        "path"?: never;
        "cookie"?: never;
      };
      "requestBody": {
        "content": {
          "application/json": {
            "target_user_id": Schemas["Uuid"];
            "conversation_id"?: Schemas["Uuid"];
            "message_id"?: Schemas["Uuid"];
            "reason": "spam" | "harassment" | "illegal" | "other";
            "note"?: string;
          };
        };
      };
      "responses": {
        /** Recorded */
        201: {
          "content": {
            "application/json": {
              "id": Schemas["Uuid"];
            };
          };
        };
        /** Does not exist or no access (not distinguished) */
        404: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Rate limit exceeded (BR-025) */
        429: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
      };
    };
  };
  "/v1/admin/auth/setup/check": {
    /** Check the link of `create-admin` or `reset-admin` without using it up (BR-027, ADR-0033) */
    "post": {
      "parameters": {
        "query"?: never;
        "header"?: never;
        "path"?: never;
        "cookie"?: never;
      };
      "requestBody": {
        "content": {
          "application/json": {
            "setup_token": string;
          };
        };
      };
      "responses": {
        /** The link can be used now */
        200: {
          "content": {
            "application/json": {
              "email": string;
            };
          };
        };
        /** Invalid input */
        400: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Verification/reset token unknown, expired or already used (not distinguished) */
        410: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Rate limit exceeded (BR-025) */
        429: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
      };
    };
  };
  "/v1/admin/auth/setup": {
    /** Choose the password and get the secret for the codes (BR-002, BR-027) */
    "post": {
      "parameters": {
        "query"?: never;
        "header"?: never;
        "path"?: never;
        "cookie"?: never;
      };
      "requestBody": {
        "content": {
          "application/json": {
            "setup_token": string;
            "password": string;
          };
        };
      };
      "responses": {
        /** Secret and otpauth URI to scan */
        200: {
          "content": {
            "application/json": {
              "otpauth_uri": string;
            };
          };
        };
        /** Invalid input */
        400: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Verification/reset token unknown, expired or already used (not distinguished) */
        410: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Password does not satisfy BR-002; `code` is `password.too_short`, `password.too_long` or `password.breached` */
        422: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Rate limit exceeded (BR-025) */
        429: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Dependency temporarily failing (e.g. hook timeout); may be retried */
        503: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
      };
    };
  };
  "/v1/admin/auth/setup/confirm": {
    /** Confirm the first code; the account can be used and is signed in */
    "post": {
      "parameters": {
        "query"?: never;
        "header"?: never;
        "path"?: never;
        "cookie"?: never;
      };
      "requestBody": {
        "content": {
          "application/json": {
            "setup_token": string;
            "code": string;
          };
        };
      };
      "responses": {
        /** Signed in to the administration. Refresh token in the cookie `__Host-chatcore_admin` */
        200: {
          "content": {
            "application/json": Schemas["AdminTokenResponse"];
          };
        };
        /** Invalid input */
        400: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Verification/reset token unknown, expired or already used (not distinguished) */
        410: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Business rule violation (code tells which BR) */
        422: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Rate limit exceeded (BR-025) */
        429: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
      };
    };
  };
  "/v1/admin/auth/login": {
    /** Sign in to the administration, first step (BR-027, ADR-0033) */
    "post": {
      "parameters": {
        "query"?: never;
        "header"?: never;
        "path"?: never;
        "cookie"?: never;
      };
      "requestBody": {
        "content": {
          "application/json": {
            "email": string;
            "password": string;
          };
        };
      };
      "responses": {
        /** The password is right; the code comes next */
        202: {
          "content": {
            "application/json": {
              "mfa_token": string;
            };
          };
        };
        /** Invalid input */
        400: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Wrong credentials (generic message) */
        401: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Rate limit exceeded (BR-025) */
        429: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Dependency temporarily failing (e.g. hook timeout); may be retried */
        503: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
      };
    };
  };
  "/v1/admin/auth/login/mfa": {
    /** Complete the sign-in with a code; the session ends after 24 hours */
    "post": {
      "parameters": {
        "query"?: never;
        "header"?: never;
        "path"?: never;
        "cookie"?: never;
      };
      "requestBody": {
        "content": {
          "application/json": {
            "mfa_token": string;
            "code": string;
          };
        };
      };
      "responses": {
        /** Signed in to the administration. Refresh token in the cookie `__Host-chatcore_admin` */
        200: {
          "content": {
            "application/json": Schemas["AdminTokenResponse"];
          };
        };
        /** Invalid input */
        400: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Wrong credentials (generic message) */
        401: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Business rule violation (code tells which BR) */
        422: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Rate limit exceeded (BR-025) */
        429: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
      };
    };
  };
  "/v1/admin/auth/verify": {
    /** Enter a new code in a session that exists (BR-027, RV-019) */
    "post": {
      "parameters": {
        "query"?: never;
        "header"?: never;
        "path"?: never;
        "cookie"?: never;
      };
      "requestBody": {
        "content": {
          "application/json": {
            "code": string;
          };
        };
      };
      "responses": {
        /** Accepted */
        204: {
          "content"?: never;
        };
        /** Business rule violation (code tells which BR) */
        422: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Rate limit exceeded (BR-025) */
        429: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
      };
    };
  };
  "/v1/admin/auth/refresh": {
    /** Rotate the refresh token of the administration, issue a new access token (ADR-0030, ADR-0033) */
    "post": {
      "parameters": {
        "query"?: never;
        "header"?: never;
        "path"?: never;
        "cookie"?: never;
      };
      "requestBody"?: never;
      "responses": {
        /** Signed in to the administration. Refresh token in the cookie `__Host-chatcore_admin` */
        200: {
          "content": {
            "application/json": Schemas["AdminTokenResponse"];
          };
        };
        /** Missing or invalid token */
        401: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** The `Origin` header is missing or names another site; `code` is `origin_not_allowed` */
        403: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
      };
    };
  };
  "/v1/admin/auth/logout": {
    /** Sign out of the administration */
    "post": {
      "parameters": {
        "query"?: never;
        "header"?: never;
        "path"?: never;
        "cookie"?: never;
      };
      "requestBody"?: never;
      "responses": {
        /** Session revoked, cookie deleted */
        204: {
          "content"?: never;
        };
        /** The `Origin` header is missing or names another site; `code` is `origin_not_allowed` */
        403: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
      };
    };
  };
  "/v1/admin/reports": {
    /** Report queue (FR-093), without content */
    "get": {
      "parameters": {
        "query"?: {
          "status"?: "open" | "actioned" | "dismissed";
          "cursor"?: Schemas["Cursor"];
          "limit"?: number;
        };
        "header"?: never;
        "path"?: never;
        "cookie"?: never;
      };
      "requestBody"?: never;
      "responses": {
        /** Reported people, or decisions */
        200: {
          "content": {
            "application/json": {
              "items": Schemas["ReportGroup"][];
              /** How many people are waiting, without the caller */
              "open_people": number;
              /** There is an open report about the chat account of the caller, which somebody else has to handle */
              "own_reports": boolean;
              "next_cursor"?: Schemas["Cursor"] | null;
            };
          };
        };
        /** A member, but without a sufficient role for the operation */
        403: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
      };
    };
  };
  "/v1/admin/reports/{report_id}": {
    /** One report with the reported message (FR-093); audited */
    "get": {
      "parameters": {
        "query"?: never;
        "header"?: never;
        "path": {
          "report_id": Schemas["Uuid"];
        };
        "cookie"?: never;
      };
      "requestBody"?: never;
      "responses": {
        /** The report */
        200: {
          "content": {
            "application/json": Schemas["Report"];
          };
        };
        /** A member, but without a sufficient role for the operation */
        403: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Does not exist or no access (not distinguished) */
        404: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
      };
    };
  };
  "/v1/admin/reports/{report_id}/context": {
    /** The messages before the reported one (BR-023); audited */
    "get": {
      "parameters": {
        "query"?: {
          "from_seq"?: number;
          "to_seq"?: number;
        };
        "header"?: never;
        "path": {
          "report_id": Schemas["Uuid"];
        };
        "cookie"?: never;
      };
      "requestBody"?: never;
      "responses": {
        /** Oldest first, at most 20 */
        200: {
          "content": {
            "application/json": {
              "items": Schemas["ReportedMessage"][];
            };
          };
        };
        /** Invalid input */
        400: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** A member, but without a sufficient role for the operation */
        403: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Does not exist or no access (not distinguished) */
        404: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
      };
    };
  };
  "/v1/admin/reports/{report_id}/pictures/{attachment_id}": {
    /** Link to the copy of a reported picture (BR-023); audited */
    "get": {
      "parameters": {
        "query"?: never;
        "header"?: never;
        "path": {
          "report_id": Schemas["Uuid"];
          "attachment_id": Schemas["Uuid"];
        };
        "cookie"?: never;
      };
      "requestBody"?: never;
      "responses": {
        /** Works for 5 minutes */
        200: {
          "content": {
            "application/json": {
              "url": string;
              "expires_at": Schemas["Timestamp"];
            };
          };
        };
        /** A member, but without a sufficient role for the operation */
        403: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Does not exist or no access (not distinguished) */
        404: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
      };
    };
  };
  "/v1/admin/reports/resolve": {
    /** Decide reports about one person together (FR-093); audited */
    "post": {
      "parameters": {
        "query"?: never;
        "header"?: never;
        "path"?: never;
        "cookie"?: never;
      };
      "requestBody": {
        "content": {
          "application/json": {
            "report_ids": Schemas["Uuid"][];
            "status": "actioned" | "dismissed";
            "action": "none" | "message_removed" | "user_locked";
            "note"?: string;
          };
        };
      };
      "responses": {
        /** Decided */
        200: {
          "content": {
            "application/json": Schemas["ReportGroup"];
          };
        };
        /** Invalid input */
        400: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** A member, but without a sufficient role for the operation */
        403: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Does not exist or no access (not distinguished) */
        404: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Already handled */
        409: {
          "content": {
            "application/problem+json": Schemas["Problem"] & {
              "decision"?: Schemas["ReportGroup"];
            };
          };
        };
        /** Business rule violation (code tells which BR) */
        422: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
      };
    };
  };
  "/v1/admin/reports/reopen": {
    /** Take a decision back (FR-093); audited */
    "post": {
      "parameters": {
        "query"?: never;
        "header"?: never;
        "path"?: never;
        "cookie"?: never;
      };
      "requestBody": {
        "content": {
          "application/json": {
            "decision_id": Schemas["Uuid"];
          };
        };
      };
      "responses": {
        /** Open again */
        204: {
          "content"?: never;
        };
        /** A member, but without a sufficient role for the operation */
        403: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Does not exist or no access (not distinguished) */
        404: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Business rule violation (code tells which BR) */
        422: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
      };
    };
  };
  "/v1/admin/users/{user_id}/lock": {
    /** Suspend an account (FR-094, BR-024) */
    "post": {
      "parameters": {
        "query"?: never;
        "header"?: never;
        "path": {
          "user_id": Schemas["Uuid"];
        };
        "cookie"?: never;
      };
      "requestBody": {
        "content": {
          "application/json": {
            "reason": string;
            "report_id"?: Schemas["Uuid"];
          };
        };
      };
      "responses": {
        /** Suspended; all sessions revoked within ≤ 5 s */
        204: {
          "content"?: never;
        };
        /** A member, but without a sufficient role for the operation */
        403: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Does not exist or no access (not distinguished) */
        404: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
      };
    };
  };
  "/v1/admin/users/{user_id}/unlock": {
    "post": {
      "parameters": {
        "query"?: never;
        "header"?: never;
        "path": {
          "user_id": Schemas["Uuid"];
        };
        "cookie"?: never;
      };
      "requestBody"?: never;
      "responses": {
        /** Suspension lifted */
        204: {
          "content"?: never;
        };
        /** A member, but without a sufficient role for the operation */
        403: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
      };
    };
  };
  "/v1/search/messages": {
    /** Search messages with/without diacritics (FR-100); behind feature flag search.messages */
    "get": {
      "parameters": {
        "query": {
          /** Never written to a log or a trace */
          "q": string;
          "conversation_id"?: Schemas["Uuid"];
          "sender_id"?: Schemas["Uuid"];
          /** Sent at this time or later */
          "from"?: Schemas["Timestamp"];
          /** Sent before this time */
          "before"?: Schemas["Timestamp"];
          "cursor"?: Schemas["Cursor"];
          "limit"?: number;
        };
        "header"?: never;
        "path"?: never;
        "cookie"?: never;
      };
      "requestBody"?: never;
      "responses": {
        /** Results within the searcher's read window */
        200: {
          "content": {
            "application/json": {
              "items": Schemas["Message"][];
              /** The items of this page that belong to the second part of the order */
              "unaccented_ids"?: Schemas["Uuid"][];
              "next_cursor"?: Schemas["Cursor"] | null;
            };
          };
        };
        /** Invalid input */
        400: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Missing or invalid token */
        401: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Does not exist or no access (not distinguished) */
        404: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Rate limit exceeded (BR-025) */
        429: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
        /** Dependency temporarily failing (e.g. hook timeout); may be retried */
        503: {
          "content": {
            "application/problem+json": Schemas["Problem"];
          };
        };
      };
    };
  };
}

export interface Schemas {
  /** RFC 9457 Problem Details */
  "Problem": {
    "type": string;
    "title": string;
    "status": number;
    "detail"?: string;
    "instance"?: string;
    /** Stable code for the client to translate (i18n) */
    "code"?: string;
    "trace_id"?: string;
    /** Per-field errors (validation) */
    "errors"?: {
      "pointer"?: string;
      "code"?: string;
      "detail"?: string;
    }[];
    "retry_after_seconds"?: number;
  };
  "AdminTokenResponse": {
    /** With the audience of the administration (ADR-0033) */
    "access_token": string;
    "token_type": "Bearer";
    "expires_in": number;
    /** 24 hours after the sign-in */
    "session_expires_at": Schemas["Timestamp"];
    "user": {
      "id": Schemas["Uuid"];
      "email": string;
      "display_name": string;
      "locale": Schemas["Locale"];
    };
  };
  "TokenResponse": {
    "access_token": string;
    "token_type": "Bearer";
    "expires_in": number;
    "session_id"?: Schemas["Uuid"];
    "device_id"?: Schemas["Uuid"];
    "user": Schemas["Me"];
    /** true if the account is in pending_deletion; the client asks whether to cancel (FR-011) */
    "deletion_pending"?: boolean;
  };
  "Me": {
    "id": Schemas["Uuid"];
    "status": "unverified" | "active" | "locked" | "pending_deletion" | "deleted";
    "email"?: string;
    "email_verified"?: boolean;
    "username"?: string | null;
    "display_name": string;
    "avatar_attachment_id"?: Schemas["Uuid"] | null;
    "locale": Schemas["Locale"];
    "presence_hidden": boolean;
    "push_preview_enabled": boolean;
    /** Always `none`: administrators have accounts of their own (ADR-0033) */
    "platform_role"?: "none" | "admin";
    /** Always `false` in Phase 1 (OQ-011) */
    "mfa_enabled"?: boolean;
  };
  "Session": {
    "id": Schemas["Uuid"];
    "device_name": string;
    /** Of the last sign-in or refresh; absent when the client did not send one */
    "user_agent"?: string;
    /** Country/city derived from the IP. Absent until there are real users (OQ-036) */
    "approx_location"?: string | null;
    "created_at": Schemas["Timestamp"];
    /** The last sign-in or refresh. A client that is in use refreshes about every 4.5 minutes */
    "last_seen_at": Schemas["Timestamp"];
    "current": boolean;
  };
  "PrivacyRequest": {
    "id": Schemas["Uuid"];
    "kind": "export" | "erase";
    "status": "queued" | "running" | "completed" | "cancelled" | "failed";
    "requested_at": Schemas["Timestamp"];
    "due_at": Schemas["Timestamp"];
    "completed_at"?: Schemas["Timestamp"] | null;
    "download_url"?: string | null;
  };
  /** The open reports about one person, or those that were decided together; no content */
  "ReportGroup": {
    "target_user": Schemas["UserPublic"];
    /** This is the chat account of another administrator */
    "target_is_admin": boolean;
    "target_locked": boolean;
    /** Earlier decisions with the status `actioned` */
    "earlier_violations": number;
    /** From how many people the reports are */
    "reporters": number;
    "reports": ({
      "id": Schemas["Uuid"];
      "reason": "spam" | "harassment" | "illegal" | "other";
      /** null without a message */
      "in_group": boolean | null;
      "has_message": boolean;
      "earlier_messages": number;
      "created_at": Schemas["Timestamp"];
    })[];
    /** Missing while the reports are open */
    "decision"?: {
      "id": Schemas["Uuid"];
      "status": "actioned" | "dismissed";
      "action": "none" | "message_removed" | "user_locked";
      "note"?: string | null;
      "handled_by": Schemas["UserPublic"];
      "handled_at": Schemas["Timestamp"];
    };
  };
  "Report": {
    "id": Schemas["Uuid"];
    "reason": "spam" | "harassment" | "illegal" | "other";
    /** What the reporter wrote */
    "note"?: string | null;
    "status": "open" | "actioned" | "dismissed";
    /** null when no message was reported */
    "message"?: Schemas["ReportedMessage"] | null;
    "created_at": Schemas["Timestamp"];
  };
  /** A message as it was at the time of the report. Nobody but the reported person is named (RV-020) */
  "ReportedMessage": {
    "seq": number;
    "author": "target" | "reporter" | "other";
    /** Text or caption; missing when the content was left out */
    "text"?: string | null;
    /** Missing when the content was left out */
    "attachments"?: ({
      "id": Schemas["Uuid"];
      "kind": "picture" | "file";
      /** Of a file */
      "name"?: string | null;
      "width"?: number | null;
      "height"?: number | null;
      /** There is a copy to look at: only for pictures of the reported message */
      "available": boolean;
    })[];
    /** The sender has recalled the message since */
    "recalled_at"?: Schemas["Timestamp"] | null;
    "created_at": Schemas["Timestamp"];
  };
  /** UUID (RFC 9562). Server-generated IDs are UUIDv7. */
  "Uuid": string;
  /** RFC 3339 timestamp, UTC, with the Z suffix. */
  "Timestamp": string;
  /** Contiguous sequence number within a conversation (ADR-0007). 0 means no messages yet. */
  "Seq": number;
  /** Principal type. Clients MUST tolerate unknown values (ADR-0016). */
  "PrincipalKind": "user" | "bot" | "agent";
  "Locale": "vi" | "en";
  /** Opaque pagination cursor, base64url-encoded. Clients must not parse its content. */
  "Cursor": string;
  "UserPublic": {
    "id": Schemas["Uuid"];
    "kind": Schemas["PrincipalKind"];
    "username"?: string | null;
    "display_name": string;
    "avatar_attachment_id"?: Schemas["Uuid"] | null;
    /** true when the account has been deleted; display_name is "Deleted user". */
    "deleted"?: boolean;
  };
  "ConversationKind": "direct" | "group";
  "Role": "owner" | "admin" | "member";
  "RequestState": "none" | "pending" | "accepted" | "declined";
  /** Conversation head used for sync (ADR-0009). For a former member (me.left_at_seq is set) last_seq stops at the read window, and last_mod_seq and membership_version are 0: not told, do not compare (OQ-029) */
  "Head": {
    "last_seq": Schemas["Seq"];
    "last_mod_seq": Schemas["Seq"];
    "membership_version": number;
  };
  "MyMembership": {
    "role": Schemas["Role"];
    "member_type": Schemas["PrincipalKind"];
    "joined_at_seq": Schemas["Seq"];
    "left_at_seq"?: Schemas["Seq"] | null;
    "last_read_seq": Schemas["Seq"];
    "last_delivered_seq": Schemas["Seq"];
    /** last_seq − last_read_seq, limited to the read window (BR-013) */
    "unread_count": number;
    "muted_until"?: Schemas["Timestamp"] | "infinity" | null;
    "pinned_at"?: Schemas["Timestamp"] | null;
    "archived_at"?: Schemas["Timestamp"] | null;
    "request_state": Schemas["RequestState"];
    /** Counts the changes of muted_until, pinned_at and archived_at. Of two states of a conversation the settings of the one with the larger number count, whichever has the newer messages. Absent: 0, never changed */
    "settings_version"?: number;
    /** Only in a 1-1, true for the person who has written first until the other one accepts or writes; also true after the request was declined, which is not told (BR-019) */
    "awaiting_acceptance"?: boolean;
  };
  "ConversationSummary": {
    "id": Schemas["Uuid"];
    "kind": Schemas["ConversationKind"];
    /** For a former member (me.left_at_seq is set) the name at the removal (BR-008) */
    "title"?: string | null;
    /** For a former member the picture at the removal, null if there was none (BR-008) */
    "avatar_attachment_id"?: Schemas["Uuid"] | null;
    /** The other person; always there in a direct conversation, null in a group. A suspended account, or one that is being deleted, looks like any other: only `deleted` is told */
    "peer"?: Schemas["UserPublic"] | null;
    "status": "active" | "archived";
    "head": Schemas["Head"];
    "last_activity_at": Schemas["Timestamp"];
    /** The current members. Always there for a current member, absent for a former one (BR-008) */
    "member_count"?: number;
    "last_message"?: Schemas["Message"] | null;
    /** Only while me.request_state is pending: names of groups that both are in now (BR-019) */
    "shared_groups"?: string[];
    "me": Schemas["MyMembership"];
  };
  "Member": {
    "user": Schemas["UserPublic"];
    "member_type": Schemas["PrincipalKind"];
    "role": Schemas["Role"];
    "joined_at": Schemas["Timestamp"];
    "left_at"?: Schemas["Timestamp"] | null;
  };
  /** Receipt pointers of one member (ADR-0010) */
  "ReceiptState": {
    "user_id": Schemas["Uuid"];
    "last_delivered_seq": Schemas["Seq"];
    "last_read_seq": Schemas["Seq"];
  };
  /** How many of the other current members have received and read a message. Who joined after it is not counted */
  "ReceiptCount": {
    "seq": Schemas["Seq"];
    "delivered_count": number;
    "read_count": number;
  };
  /** Exactly one of the two fields: items in a 1-1 and in a group of up to 50 people, counts in a larger group (BR-015) */
  "ConversationReceipts": {
    /** The other current members, by user ID. Somebody who has not accepted the conversation is missing (BR-019) */
    "items"?: Schemas["ReceiptState"][];
    /** Messages of the caller among the newest 100 of the conversation, by seq. One that nobody but the caller can read is missing */
    "counts"?: Schemas["ReceiptCount"][];
  };
  /** Message type in the type registry. Clients MUST display the fallback for unknown types (FR-049). The agent.* and bot.* prefixes are reserved for Phase 2. */
  "MessageType": string;
  "MessageStatus": "pending" | "streaming" | "completed" | "cancelled" | "failed";
  "TextBlock": {
    "type": "text";
    "text": string;
    "mentions"?: {
      "user_id": Schemas["Uuid"];
      "start": number;
      "length": number;
    }[];
  };
  "AttachmentBlock": {
    "type": "attachment";
    "attachment_id": Schemas["Uuid"];
  };
  /** Structured data of a system message; the client builds the displayed sentence in its own language. system.group_created: event group_created, actor_id is the creator, data.title is the name of the group. system.member_added: event member_added, actor_id added the people in target_ids. system.member_removed: event member_removed, actor_id removed the one person in target_ids. system.member_left: event member_left, actor_id is the person who left. system.role_changed: event role_changed, actor_id is the owner, target_ids has the one person whose role is now data.role (admin or member). system.owner_transferred: event owner_transferred, the one person in target_ids is the owner now, and actor_id, the previous owner, is an admin. */
  "SystemBlock": {
    "type": "system";
    "event": string;
    "actor_id"?: Schemas["Uuid"] | null;
    "target_ids"?: Schemas["Uuid"][];
    "data"?: object;
  };
  /** Block with an unknown type. The client skips it and uses the message's fallback. */
  "UnknownBlock": {
    "type": string;
  };
  "ContentBlock": Schemas["TextBlock"] | Schemas["AttachmentBlock"] | Schemas["SystemBlock"] | Schemas["UnknownBlock"];
  "AttachmentInfo": {
    "id": Schemas["Uuid"];
    "status": "pending" | "uploaded" | "processing" | "ready" | "rejected" | "deleted";
    "name"?: string;
    "mime"?: string;
    /** Of the file that can be downloaded: for a picture that is ready the processed copy, otherwise the upload */
    "size_bytes"?: number;
    /** Of a picture as it is shown, after its orientation was applied. Known since `uploaded`, so that a client can leave the right place before the picture is `ready`; null for other files, and for a picture whose file does not say it before it is processed */
    "width"?: number | null;
    /** See width */
    "height"?: number | null;
    "scan_status"?: "not_scanned" | "clean" | "infected";
    /** A small still picture (WebP) exists; also of a GIF */
    "has_thumbnail"?: boolean;
  };
  "ReactionSummary": {
    "emoji": string;
    "count": number;
    /** The current viewer has reacted with this emoji */
    "me": boolean;
  };
  "Message": {
    "id": Schemas["Uuid"];
    "conversation_id": Schemas["Uuid"];
    "seq": Schemas["Seq"];
    "mod_seq": Schemas["Seq"];
    "sender_id": Schemas["Uuid"];
    "sender_type"?: Schemas["PrincipalKind"];
    /** Returned only to the sender; null for others and for system messages */
    "client_msg_id"?: Schemas["Uuid"] | null;
    "type": Schemas["MessageType"];
    /** null when the message has been recalled */
    "content"?: Schemas["ContentBlock"][] | null;
    "fallback"?: string | null;
    "metadata"?: object;
    "status": Schemas["MessageStatus"];
    "reply_to"?: {
      "seq": Schemas["Seq"];
      "id"?: Schemas["Uuid"];
      /** Who wrote the replied-to message, also when it has been recalled; missing when it is outside the read window (FR-045, BR-008) */
      "sender_id"?: Schemas["Uuid"];
      /** Missing under the same condition as `sender_id` */
      "type"?: Schemas["MessageType"];
      /** The beginning of the text or caption, or the name of a file; empty for a picture without a caption; null if the replied-to message has been recalled or is outside the read window */
      "preview"?: string | null;
    } | null;
    /** The files that the AttachmentBlocks of `content` name, as they are at `mod_seq`. `message.updated` with `change` `attachments` says when one is ready, was refused, or is gone (`deleted`; then only `id` and `status` are left) */
    "attachments"?: Schemas["AttachmentInfo"][];
    "reactions"?: Schemas["ReactionSummary"][];
    "created_at": Schemas["Timestamp"];
    "edited_at"?: Schemas["Timestamp"] | null;
    "deleted_at"?: Schemas["Timestamp"] | null;
    /** admin: the owner or an administrator of the group; platform: an administrator of the platform, after a report (BR-011) */
    "deleted_by_role"?: "sender" | "admin" | "platform" | null;
  };
  /** Send message request body. The server validates content against the schema of the type in the registry. */
  "MessageDraft": {
    "client_msg_id": Schemas["Uuid"];
    /** Phase 1: users can create only these 3 types */
    "type": "text" | "media" | "file";
    /** For `media` (a picture) and `file` (any other file) the server accepts one AttachmentBlock and at most one TextBlock, the caption, for now; more files are refused with the code `too_many_attachments`. Codes for the file: `not_found` (also for the file of somebody else, one for another purpose, and one that was not sent within 23 hours), `not_uploaded`, `rejected`, `already_used`; `wrong_type` when the type of the message does not fit */
    "content": (Schemas["TextBlock"] | Schemas["AttachmentBlock"])[];
    "reply_to_seq"?: Schemas["Seq"];
    "metadata"?: object;
  };
  "Envelope": {
    /** Major version of the envelope */
    "v": 1;
    "type": string;
    /** Frame ID generated by the sender */
    "id": Schemas["Uuid"];
    /** Required for server frames */
    "ts"?: Schemas["Timestamp"];
    /** ID of the client frame this frame responds to (hello_ok, pong, error); null when it responds to none */
    "ref"?: Schemas["Uuid"] | null;
    "traceparent"?: string;
    "data"?: object;
  };
  /** Capabilities known in Phase 1; stream.v1 is reserved for Phase 2. Receivers ignore unknown capabilities. */
  "Capability": string;
  "HelloData": {
    "client": {
      "name": string;
      "version": string;
    };
    "capabilities": Schemas["Capability"][];
  };
  "PingData": Record<string, never>;
  "ActivityData": {
    "state": "visible" | "hidden";
  };
  "AckDeliveredData": {
    "items": {
      "conversation_id": Schemas["Uuid"];
      "seq": Schemas["Seq"];
    }[];
  };
  "MarkReadData": {
    "conversation_id": Schemas["Uuid"];
    "seq": Schemas["Seq"];
  };
  "TypingClientData": {
    "conversation_id": Schemas["Uuid"];
    "state": "start" | "stop";
  };
  /** The people on screen. Takes the place of the previous list; an empty one ends the subscription. The current state of each follows, also of those who were in the previous list. Of several lists within a second only the last one counts. */
  "PresenceSubscribeData": {
    "user_ids": Schemas["Uuid"][];
  };
  "HelloOkData": {
    /** Incremented every time data is restored from a backup (RB-07). If it differs from the client's stored value → the client clears its local store and resyncs from scratch. */
    "data_epoch": number;
    "connection_id": Schemas["Uuid"];
    "session_id": Schemas["Uuid"];
    "server_time": Schemas["Timestamp"];
    "capabilities": Schemas["Capability"][];
    "heartbeat_interval_ms": number;
    "idle_timeout_ms": number;
    "max_client_frame_bytes": number;
    "min_client_version"?: string;
  };
  "PongData": {
    "server_time": Schemas["Timestamp"];
  };
  "MessageNewData": {
    "message": Schemas["Message"];
  };
  "MessageUpdatedData": {
    "conversation_id": Schemas["Uuid"];
    "seq": Schemas["Seq"];
    "mod_seq": Schemas["Seq"];
    "change": "edited" | "recalled" | "reactions" | "status" | "attachments";
    "message": Schemas["Message"];
  };
  "ConversationUpdatedData": {
    "conversation": Schemas["ConversationSummary"];
  };
  /** Sent only to the person it is about. conversation is their current state when the frame was made, which may be newer than change: take the state from conversation (realtime-protocol §7). Without conversation, the person has no access any more, because the group was archived when its last member left (BR-007): remove it. */
  "MembershipChangedData": {
    "conversation_id": Schemas["Uuid"];
    "change": "added" | "removed" | "role_changed" | "request_accepted";
    "conversation"?: Schemas["ConversationSummary"];
  };
  "ReadMarkerData": {
    "conversation_id": Schemas["Uuid"];
    "last_read_seq": Schemas["Seq"];
    "last_delivered_seq": Schemas["Seq"];
  };
  /** Other members' pointers. Groups > 50 people: only receipt.summary is sent. */
  "ReceiptData": {
    "conversation_id": Schemas["Uuid"];
    "receipt": Schemas["ReceiptState"];
  };
  "ReceiptSummaryData": {
    "conversation_id": Schemas["Uuid"];
    "items": Schemas["ReceiptCount"][];
  };
  "TypingServerData": {
    "conversation_id": Schemas["Uuid"];
    "user_id": Schemas["Uuid"];
    "state": "start" | "stop";
  };
  /** hidden means that the person who asks may not see this status. It is the same answer for every reason: no shared conversation, somebody hides their status, no such account. last_seen_at has a value only with offline, and is null when nothing is known about it. */
  "PresenceData": {
    "user_id": Schemas["Uuid"];
    "status": "online" | "offline" | "hidden";
    "last_seen_at"?: Schemas["Timestamp"] | null;
  };
  "ResyncRequiredData": {
    "scope": "all" | "conversation";
    "conversation_id"?: Schemas["Uuid"];
    "reason": "stream_trimmed" | "broker_reconnected" | "server_request";
  };
  "ReconnectData": {
    "after_ms": number;
    "reason": "draining" | "rebalancing";
  };
  "NoticeData": {
    "code": string;
    "message": string;
    "sunset_at"?: Schemas["Timestamp"];
  };
  "ErrorData": {
    "code": "invalid_frame" | "forbidden" | "rate_limited" | "payload_too_large" | "capability_not_negotiated" | "hello_required" | "internal";
    "message"?: string;
    "retryable": boolean;
    "retry_after_ms"?: number;
  };
  "HelloFrame": Schemas["Envelope"] & {
    "type"?: "hello";
    "data": Schemas["HelloData"];
  };
  "HelloOkFrame": Schemas["Envelope"] & {
    "type"?: "hello_ok";
    "data": Schemas["HelloOkData"];
  } & Required<Pick<Schemas["Envelope"], "ts">>;
  "PingFrame": Schemas["Envelope"] & {
    "type"?: "ping";
    "data"?: Schemas["PingData"];
  };
  "PongFrame": Schemas["Envelope"] & {
    "type"?: "pong";
    "ref": Schemas["Uuid"];
    "data": Schemas["PongData"];
  } & Required<Pick<Schemas["Envelope"], "ts">>;
  "ActivityFrame": Schemas["Envelope"] & {
    "type"?: "activity";
    "data": Schemas["ActivityData"];
  };
  "AckDeliveredFrame": Schemas["Envelope"] & {
    "type"?: "ack_delivered";
    "data": Schemas["AckDeliveredData"];
  };
  "MarkReadFrame": Schemas["Envelope"] & {
    "type"?: "mark_read";
    "data": Schemas["MarkReadData"];
  };
  "TypingClientFrame": Schemas["Envelope"] & {
    "type"?: "typing";
    "data": Schemas["TypingClientData"];
  };
  "PresenceSubscribeFrame": Schemas["Envelope"] & {
    "type"?: "presence_subscribe";
    "data": Schemas["PresenceSubscribeData"];
  };
  "MessageNewFrame": Schemas["Envelope"] & {
    "type"?: "message.new";
    "data": Schemas["MessageNewData"];
  } & Required<Pick<Schemas["Envelope"], "ts">>;
  "MessageUpdatedFrame": Schemas["Envelope"] & {
    "type"?: "message.updated";
    "data": Schemas["MessageUpdatedData"];
  } & Required<Pick<Schemas["Envelope"], "ts">>;
  "ConversationUpdatedFrame": Schemas["Envelope"] & {
    "type"?: "conversation.updated";
    "data": Schemas["ConversationUpdatedData"];
  } & Required<Pick<Schemas["Envelope"], "ts">>;
  "MembershipChangedFrame": Schemas["Envelope"] & {
    "type"?: "membership.changed";
    "data": Schemas["MembershipChangedData"];
  } & Required<Pick<Schemas["Envelope"], "ts">>;
  "ReadMarkerFrame": Schemas["Envelope"] & {
    "type"?: "read_marker";
    "data": Schemas["ReadMarkerData"];
  } & Required<Pick<Schemas["Envelope"], "ts">>;
  "ReceiptFrame": Schemas["Envelope"] & {
    "type"?: "receipt";
    "data": Schemas["ReceiptData"];
  } & Required<Pick<Schemas["Envelope"], "ts">>;
  "ReceiptSummaryFrame": Schemas["Envelope"] & {
    "type"?: "receipt.summary";
    "data": Schemas["ReceiptSummaryData"];
  } & Required<Pick<Schemas["Envelope"], "ts">>;
  "TypingServerFrame": Schemas["Envelope"] & {
    "type"?: "typing";
    "data": Schemas["TypingServerData"];
  } & Required<Pick<Schemas["Envelope"], "ts">>;
  "PresenceFrame": Schemas["Envelope"] & {
    "type"?: "presence";
    "data": Schemas["PresenceData"];
  } & Required<Pick<Schemas["Envelope"], "ts">>;
  "ResyncRequiredFrame": Schemas["Envelope"] & {
    "type"?: "resync_required";
    "data": Schemas["ResyncRequiredData"];
  } & Required<Pick<Schemas["Envelope"], "ts">>;
  "ReconnectFrame": Schemas["Envelope"] & {
    "type"?: "reconnect";
    "data": Schemas["ReconnectData"];
  } & Required<Pick<Schemas["Envelope"], "ts">>;
  "NoticeFrame": Schemas["Envelope"] & {
    "type"?: "notice";
    "data": Schemas["NoticeData"];
  } & Required<Pick<Schemas["Envelope"], "ts">>;
  "ErrorFrame": Schemas["Envelope"] & {
    "type"?: "error";
    "data": Schemas["ErrorData"];
  } & Required<Pick<Schemas["Envelope"], "ts">>;
  "ClientFrame": Schemas["HelloFrame"] | Schemas["PingFrame"] | Schemas["ActivityFrame"] | Schemas["AckDeliveredFrame"] | Schemas["MarkReadFrame"] | Schemas["TypingClientFrame"] | Schemas["PresenceSubscribeFrame"];
  "ServerFrame": Schemas["HelloOkFrame"] | Schemas["PongFrame"] | Schemas["MessageNewFrame"] | Schemas["MessageUpdatedFrame"] | Schemas["ConversationUpdatedFrame"] | Schemas["MembershipChangedFrame"] | Schemas["ReadMarkerFrame"] | Schemas["ReceiptFrame"] | Schemas["ReceiptSummaryFrame"] | Schemas["TypingServerFrame"] | Schemas["PresenceFrame"] | Schemas["ResyncRequiredFrame"] | Schemas["ReconnectFrame"] | Schemas["NoticeFrame"] | Schemas["ErrorFrame"];
}
