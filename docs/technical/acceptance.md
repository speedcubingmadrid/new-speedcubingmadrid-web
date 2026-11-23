# MVP acceptance matrix

Every acceptance item of the spec (MVP criteria and cut-over criteria) and of the M6 checklist, mapped to the evidence that covers it. Status: **auto** (automated test, runs in CI), **E2E** (Playwright in `e2e/`, runs against the local stack, nightly and after deploy), **manual** (a step a person runs), **blocked** (needs something we do not have yet).

Blockers: **U-04** Stripe account access (test keys, product, webhook endpoint; real cards, 3DS, test clocks), **U-05** Google Workspace and the domain (SPF/DKIM/DMARC, Gmail send, real inboxes), **Q-004** staging deploy (SSH exposure, workflow not created yet), **U-02/U-03** AWS and DNS for the staging host.

E2E specs in `e2e/tests/` (names used below → files): `public` → `01-public-site.spec.ts`, `register` → `02-register-login.spec.ts`, `join` → `03-join.spec.ts`, `members-area` → `04-members-area.spec.ts`, `admin` → `05-admin.spec.ts`, `security` → `06-security.spec.ts`, `quality` → `07-quality.spec.ts`, `admin-security` → `08-admin-security.spec.ts`. See [e2e-tests](e2e-tests.md).

Test locations: unit tests in `tests/Ams.<Module>.Tests`, integration tests in `tests/Ams.Api.IntegrationTests` (Testcontainers, in-process API), architecture in `tests/Ams.ArchitectureTests`. Names are xUnit method names; a bare file name means the file in the integration project folder named in the row.

## MVP acceptance checklist (M6)

| Criterion | Covered by | Status |
| --- | --- | --- |
| Join without account (adult) | `Membership/JoinEndpointsTests`: `Anonymous_join_creates_the_account_signs_in_and_opens_a_checkout`, `Anonymous_join_requires_altcha`, `Existing_email_answers_409_account_exists_and_writes_nothing`; `Membership/WebhookTests`: `Join_opens_a_twelve_month_period_and_records_the_payment_with_fiscal_data`; `Membership/SimulatorTests`: `Paying_runs_the_webhook_flow_in_process_and_redirects_to_the_success_url`; E2E `join` | auto + E2E on the simulator. Real Stripe: blocked U-04 |
| Join with an existing account | `JoinEndpointsTests`: `Signed_in_user_fills_the_missing_data_and_gets_a_checkout`, `Signed_in_join_keeps_the_locked_birth_date`, `Member_cannot_join_again`, `Checkout_resume_reuses_an_open_session_and_creates_a_new_one_when_it_expired`; E2E `join` | auto + E2E |
| Join of a 14-year-old and a 16-year-old (guardian pays) | `JoinEndpointsTests`: `A_16_year_old_pays_with_the_guardian_as_stripe_customer`, `Under_14_consents_are_recorded_as_the_guardians`; `RegistrationEndpointsTests`: `Created_teen_stores_the_guardian`, `Minor_without_guardian_is_rejected_and_creates_no_account`; `Ams.Membership.Tests/ConsentPolicyTests`, `RegistrationValidationTests`; E2E `join` (minors) | auto + E2E |
| Payment success, decline, 3DS | Success and decline on the simulator: `SimulatorTests`: `The_checkout_page_is_labelled_as_a_simulator_and_offers_the_three_buttons`, `A_rejected_payment_shows_the_page_again_with_an_error_and_a_cancel_goes_to_the_cancel_url`. Real test cards (success `4242 4242 4242 4242`, decline `4000 0000 0000 0002`, 3DS `4000 0025 0000 3155`) | simulator: auto; real cards and 3DS: manual, blocked U-04 (results go to [stripe.md](stripe.md)) |
| Renewal | `WebhookTests`: `Renewal_adds_a_contiguous_period_and_a_second_payment`; `Ams.Membership.Tests/PeriodCalculatorTests`: `Renewal_starts_where_the_paid_time_ends_when_renewing_early`; `SimulatorTests`: `The_portal_schedules_cancels_reactivates_fails_and_renews_through_the_webhook_processor` | auto (events); test clock blocked U-04 |
| Failed payment with retries | `WebhookTests`: `A_failed_payment_puts_the_account_in_payment_pending`; `MembershipStateCalculatorTests`: `Failed_renewal_keeps_the_member_pending_through_the_retry_window_then_expires`, `Stripe_giving_up_ends_the_period_at_its_original_date`; `ExpireTests`: `A_failing_renewal_inside_the_retry_window_is_left_open_then_expires` | auto (our reaction); Stripe's real retry schedule blocked U-04 |
| Cancel at period end, reactivation | `SelfServiceTests`: `Cancel_schedules_the_end_refreshes_the_row_and_queues_one_mail`, `Reactivate_undoes_the_scheduled_end_and_queues_the_mail`, `Cancel_then_reactivate_round_trips`; `WebhookTests`: `Cancel_at_period_end_toggles_between_scheduled_cancellation_and_member`; E2E `members-area` | auto + E2E |
| Expiry | `ExpireTests`: `A_lapsed_period_is_closed_as_expired_once_and_the_job_is_idempotent`, `A_cancelled_subscription_ends_as_cancelled`; `WebhookTests`: `Subscription_deleted_marks_it_ended_but_keeps_the_paid_period_open`; `MembershipStateCalculatorTests`: `Ended_period_without_renewal_is_expired_even_with_an_open_checkout` | auto; test clock blocked U-04 |
| Duplicate and out-of-order events do not duplicate payments or periods | `WebhookTests`: `A_duplicate_event_answers_200_and_changes_nothing`, `Events_in_the_wrong_order_end_in_the_same_state`, `A_refund_that_arrives_before_the_invoice_is_picked_up_when_the_invoice_is_processed`, `An_unknown_account_is_recorded_and_ignored_with_a_note`, `Events_of_another_kind_are_stored_and_ignored`, `Bad_or_missing_signature_is_a_400_and_stores_nothing`, `A_failed_processing_answers_500_and_the_retry_of_the_same_event_succeeds`, `A_failure_in_the_middle_leaves_no_partial_changes`; `Ams.Stripe.Tests/WebhookTests` (tampered body, wrong secret, stale, malformed header) | auto. Replay with the Stripe CLI: manual, blocked U-04 |
| Public list excludes under-14 and non-consenting; totals match | `Membership/AdminMembersTests`: `The_public_list_shows_only_active_14_plus_members_with_consent_and_counts_everyone`, `A_consent_change_and_membership_events_invalidate_the_cache`; `Ams.Membership.Tests/PrivacyTests`, `ConsentPolicyTests`; E2E `public` (`/socios`) | auto + E2E |
| `content_editor` and role-less users cannot reach `/admin` or `/api/admin` | `Privacy/AdminDataAccessTests`: `Every_admin_endpoint_requires_the_board_policy_except_the_panel_session_ones`, `A_content_editor_gets_403_from_every_other_admin_endpoint_and_anonymous_callers_401`, `A_content_editor_has_no_way_into_the_member_area_or_the_job_dashboard`; `Admin/AdminAuthTests`: `Admin_api_requires_the_admin_cookie`, `A_member_cookie_cannot_reach_the_admin_api`, `Content_editor_reaches_me_but_not_board_endpoints`; `SecurityHeadersTests.Every_admin_endpoint_requires_authorization`; `Membership/AdminMembersTests.The_content_editor_role_cannot_use_any_member_endpoint_but_the_board_can`; E2E `admin`, `security` | auto + E2E |
| Viewing and exporting sensitive data is logged | `Membership/AdminMembersTests`: `Sensitive_columns_need_the_flag_and_a_reason_and_are_logged_without_values`, `The_csv_export_lists_the_filtered_members_with_metadata_and_audits_the_columns`, `The_file_shows_periods_payments_consents_and_hides_sensitive_values_until_revealed`; `AuditLogTests.Sensitive_views_are_logged_as_sensitive_view`; `Privacy/SensitiveLogsTests.No_sensitive_value_reaches_the_logs_during_the_data_flows`; E2E `admin` | auto + E2E |
| E-mails reach the inbox with SPF, DKIM and DMARC | Rendering, queue and transport are tested (`Ams.Messaging.Tests/EmailRendererTests`, `EmailQueueTests`, `EmailTransportTests`); delivery is not | blocked U-05 (domain, Google Workspace). Manual afterwards: send each template to Gmail and Outlook, read the headers, record in `docs/functional/emails.md` |
| Backup restore tested | Local drill done, see [operations.md](operations.md#restore-drill-local-m65); `Ams.SharedKernel.Tests/EncryptedConvertersTests.A_restored_key_ring_decrypts_old_data_and_a_fresh_one_does_not` guards the key-ring property in CI | local: done. Encrypted `age` backup and off-host copy on the server: blocked Q-004 / U-02 |

## Spec cut-over criteria ("Pruebas y criterios de aceptación")

| Criterion | Covered by | Status |
| --- | --- | --- |
| All active WordPress members appear active with the same renewal date | Needs the WordPress export and the import tool | blocked (phase 5, not in the MVP) |
| No Stripe subscription duplicated or cancelled by the migration | Same, plus real Stripe | blocked (phase 5, U-04) |
| 2025 and 2026 standings match or each difference is explained | Golden-case tests of the `LeagueEngine` | blocked (phase 2) |
| Sign-up, renewal, cancellation and failed payment end to end in test mode | See the MVP rows above | simulator: auto + E2E; Stripe test mode: blocked U-04 |
| WCA login and e-mail login; guardianships; linking | E-mail login: `AuthEndpointsTests` (all), `TwoFactorEndpointsTests`; E2E `register`, `security` | e-mail: auto + E2E; WCA login and guardianships: not built yet (phase 1) |
| E-mails reach the inbox (not spam) on Gmail and Outlook | See above | blocked U-05 |
| Backup restore tested | See above | local done; server blocked Q-004 |
| Security: ZAP, CodeQL, Trivy, securityheaders A, lockout and limits, panel behind Google 2FA, external review | Headers and CSP: `SecurityHeadersTests`. Lockout: `AuthEndpointsTests.Five_failures_lock_the_account_and_hide_it_behind_the_generic_error`; `TwoFactorEndpointsTests.Wrong_codes_lock_the_account_after_five_failures_even_for_the_right_code`. Limits: `AuthEndpointsTests.Auth_endpoints_are_rate_limited_per_client_ip`, `Forgot_password_has_its_own_stricter_limit`; `JoinEndpointsTests.Join_is_rate_limited_per_ip`. CodeQL and Trivy: CI jobs ([ci-cd.md](ci-cd.md)) | lockout, limits, headers: auto. CodeQL and Trivy: CI. ZAP baseline and securityheaders.com: manual on staging (Q-004). Google 2FA: blocked U-05. Board reset of the 2FA of a member, unlock and close sessions: `Admin/AdminAccountSecurityTests`, UI in E2E `admin-security`. External review: user-side |
| Old URLs redirect to the new ones | Redirect map not built | open (phase 5) |

## M6.1 automated suite

| Item | Covered by | Status |
| --- | --- | --- |
| Username | `Ams.Identity.Tests/UsernameGeneratorTests`; `IdentityDataTests` (uniqueness in the database) | auto |
| NIF / NIE | `Ams.Identity.Tests/NifValidatorTests`; `Ams.Membership.Tests/ProfileValidationTests` | auto |
| Age | `Ams.Identity.Tests/AgeCalculatorTests`; `Ams.Membership.Tests/ConsentPolicyTests` | auto |
| Periods | `Ams.Membership.Tests/PeriodCalculatorTests` (Madrid calendar, leap day, DST) | auto |
| State calculator | `Ams.Membership.Tests/MembershipStateCalculatorTests` | auto |
| Reminders | `Ams.Membership.Tests/RenewalReminderPlannerTests` (renewal notice 30 days before; checkout reminders at 24 h and 7 days); `Membership/NotificationTests` | auto |
| HIBP | `Ams.Identity.Tests/HibpPasswordValidatorTests` (prefix only is sent, padding, timeout and server error fail open, disabled) | auto |
| ALTCHA | `Ams.Identity.Tests/AuthPrimitivesTests` (valid, expired, replayed, tampered, wrong key, disabled); integration `Altcha_*` tests in `AuthEndpointsTests`, `RegistrationEndpointsTests`, `JoinEndpointsTests`, `ContactEndpointsTests` | auto |
| MIME / file type | `DocumentSniffer` is internal; covered through the API in `Membership/MemberDocumentsTests`: `Every_allowed_type_is_accepted_by_its_magic_bytes_whatever_the_file_name`, `Files_of_other_types_are_rejected_even_with_an_allowed_name`, `A_file_over_20_MB_is_rejected_and_leaves_nothing_behind`, `Download_names_drop_paths_and_odd_characters_and_use_the_proven_extension` | auto (integration) |
| Converters | `Ams.SharedKernel.Tests/EncryptedConvertersTests` (string, date, purpose isolation, Unicode, tampering, restored key ring) | auto |
| Auth including enumeration | `AuthEndpointsTests`: `Register_with_an_existing_email_looks_identical_and_mails_the_owner`, `Forgot_password_answers_the_same_for_known_and_unknown_emails`, `Login_unknown_email_and_wrong_password_are_indistinguishable`, `Changing_to_an_email_in_use_answers_like_success_and_notifies_its_owner`; `RegistrationEndpointsTests.Existing_email_writes_nothing_and_answers_like_a_new_account` | auto |
| Admin permission matrix | `Privacy/AdminDataAccessTests` (every admin endpoint by policy, role by role, recent authentication for sensitive actions); `Admin/AdminRolesTests`; `Admin/AdminRecentAuthTests` | auto |
| Signed Stripe events (duplicate, out of order, unknown, bad signature) | `Membership/WebhookTests` (see the MVP rows) | auto |
| Public list | `Membership/AdminMembersTests.The_public_list_shows_only_active_14_plus_members_with_consent_and_counts_everyone` | auto |
| Migrations | `MigrationsTests` (history tables, schemas, initial migration per module); `MembershipBillingDataTests` | auto |
| Architecture | `Ams.ArchitectureTests/ModuleRulesTests` (public surface, cross-module use only through contracts, domain without EF/ASP.NET, SharedKernel independence) | auto |
| E2E | `e2e/` specs `public`, `register`, `join`, `members-area`, `admin`, `security` | E2E |
| Coverage report | [coverage.md](coverage.md) | done |
| `LeagueEngine` rules and golden cases | Phase 2 | not in the MVP |
| WCA login E2E, guardian account switch, collaboration request, edit and publish a page | Phases 1 to 3 | not in the MVP |

Back to [technical index](README.md).
