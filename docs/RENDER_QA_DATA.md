# Disposable Render QA data
Synthetic-only. This seeder runs only when Staging, SQLite, Demo:AllowStagingSqlite=true, Demo:SeedQaData=true, and a strong Demo:QaPassword is supplied via secret environment variables. Never set these on production. No shared admin account is created; no existing data is deleted or overwritten.
- qa-patient01@example.test: populated patient
- qa-patient02@example.test: second patient / ownership checks
- qa-patient03@example.test: empty patient
- qa-patient04@example.test: security changes
- qa-patient05@example.test: MFA enrollment
- qa-nurse01@example.test through qa-nurse26@example.test: caregiver accounts, including unapproved #25 and no-slot #26.
- All QA accounts initially use the deployment's private Demo:QaPassword. No password in source.
- 24 caregivers with future availability, 25 approved, 1 unapproved; 26 bookings across six statuses; 9 reviews; 6 conversations with 30 messages and synthetic attachments; two patients with private family members and addresses; support, requests, posts and notifications.
- Stable IDs identify synthetic records (prefix daca0000); free slots are generated from the runtime date. Restarting with the same DB preserves user edits; a fresh ephemeral DB regenerates the fixture.
- External Google, SMTP, push and upload scanning remain subject to their own real provider configuration. A pre-seeded known PNG is for read/download UI; actual uploads still require the scanner.
- Free Render's disk is not durable. New deployments or spin-down may reset all disposable data; do not store real patient data.
