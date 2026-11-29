# Patient API completion: first implementation batch

Base: af15ed76197c5d2c1b21ae773faf3e4115e8b92c. No deployment or test pass is implied by this commit.

## Implemented in this branch
- POST /api/v1/bookings/{id}/reschedule: authenticated booking owner, future Pending/Accepted booking, same approved caregiver, eligible free slot. Reconfirmation is required: status becomes Pending. Booking ID and price remain unchanged. Writes, audit history and notification are transactional.
- GET /api/v1/nurses/search: query, minRating, availableFrom, availableTo, sort (recommended or top-rated), alongside existing filters. Returns averageRating, reviewCount, nearestFreeSlot (UTC timestamp or null).
- Added domain rescheduling tests and updated source-derived integration artifacts.

## Still required
Family profiles and recipient/care note snapshots; conversations and private attachments; notification preferences, verified delivery; questionnaire; public consented testimonials, care requests and posts; verified email changes and structured map/address fields. Payment screens are informational until a real provider is selected.
No real clinical data should be used for testing. CI and live HTTP verification remain required.
