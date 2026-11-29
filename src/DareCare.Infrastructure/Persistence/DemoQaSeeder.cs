using DareCare.Domain;
using DareCare.Domain.Entities;
using DareCare.Infrastructure.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace DareCare.Infrastructure.Persistence;

// Called only from explicitly opted-in disposable Staging SQLite. Never seeds an admin,
// modifies existing accounts, publishes real patient data, or changes production schema.
public static class DemoQaSeeder
{
    private static Guid Key(int n) => Guid.Parse($"daca0000-0000-4000-8000-{n:D12}");
    private static string PatientEmail(int n) => $"qa-patient{n:D2}@example.test";
    private static string NurseEmail(int n) => $"qa-nurse{n:D2}@example.test";

    public static async Task SeedAsync(IServiceProvider provider, string? password)
    {
        if (string.IsNullOrWhiteSpace(password) || password.Length < 16)
            throw new InvalidOperationException("Demo:QaPassword must be configured with a strong synthetic-only password.");
        var db = provider.GetRequiredService<DareCareDbContext>();
        if (!db.Database.IsSqlite()) throw new InvalidOperationException("QA seed requires SQLite.");
        var users = provider.GetRequiredService<UserManager<ApplicationUser>>();
        var now = DateTime.UtcNow;
        await using var tx = await db.Database.BeginTransactionAsync();

        // The whole initial graph commits atomically. A persisted graph is not reset on restart.
        var existing = await users.FindByIdAsync(Key(1001).ToString());
        if (existing is not null)
        {
            if (!await users.IsInRoleAsync(existing, AppRoles.Patient))
                throw new InvalidOperationException("QA seed identity collision.");
            await AddFutureSlotsAsync(db, now);
            await db.SaveChangesAsync();
            await tx.CommitAsync();
            Console.WriteLine("DareCare QA: existing synthetic graph preserved; future availability refreshed.");
            return;
        }

        async Task<ApplicationUser> CreateUser(int id, string email, string name, string role)
        {
            if (await users.FindByIdAsync(Key(id).ToString()) is not null || await users.FindByEmailAsync(email) is not null)
                throw new InvalidOperationException("QA seed reserved identity collision; no existing account was modified.");
            var user = new ApplicationUser
            {
                Id = Key(id), UserName = email, Email = email, EmailConfirmed = true,
                FullName = name, IsActive = true, PhoneNumber = null
            };
            if (!(await users.CreateAsync(user, password)).Succeeded ||
                !(await users.AddToRoleAsync(user, role)).Succeeded)
                throw new InvalidOperationException("QA seed account creation failed; check the password policy.");
            return user;
        }

        var patientNames = new[] { "QA Mariam Patient", "QA Omar Other Patient", "QA Empty Patient", "QA Security Patient", "QA MFA Patient" };
        var patients = new List<ApplicationUser>();
        for (var p = 1; p <= patientNames.Length; p++)
        {
            var user = await CreateUser(1000 + p, PatientEmail(p), patientNames[p - 1], AppRoles.Patient);
            patients.Add(user);
            db.Patients.Add(new PatientProfile { Id = Key(4000 + p), UserId = user.Id, City = p == 2 ? "Cairo" : "Mansoura" });
            db.PatientNotificationPreferences.Add(new PatientNotificationPreference { PatientUserId = user.Id, CareTips = true });
        }
        await db.SaveChangesAsync();

        var services = await db.CareServices.Where(s => s.IsActive).OrderBy(s => s.Name).ToListAsync();
        var elderly = services.Single(s => s.Name == "Elderly Home Nursing");
        var wound = services.Single(s => s.Name == "Wound Dressing");
        var injection = services.Single(s => s.Name == "Injection Visit");
        var care = new[] { elderly, wound, injection };
        var names = new[] { "Nour", "Salma", "Ahmed", "Youssef", "Hana", "Omar", "Farah", "Mona", "Karim", "Sara", "Laila", "Ali", "Nada", "Amr", "Yasmin", "Hassan", "Aya", "Mariam", "Mostafa", "Reem", "Huda", "Khaled", "Dina", "Tarek", "Unapproved", "No Slots" };
        var cities = new[] { "Mansoura", "Cairo", "Alexandria", "Giza", "Tanta" };
        var nurses = new List<NurseProfile>();
        var nurseUsers = new List<ApplicationUser>();
        for (var n = 1; n <= names.Length; n++)
        {
            var user = await CreateUser(2000 + n, NurseEmail(n), $"QA {names[n - 1]} Caregiver", AppRoles.Nurse);
            nurseUsers.Add(user);
            var city = n == 1 || n == 3 || n == 26 ? "Mansoura" : cities[(n - 1) % cities.Length];
            var profile = new NurseProfile
            {
                Id = Key(3000 + n), UserId = user.Id, LicenseNumber = $"SYNTHETIC-QA-{n:D2}",
                Bio = "Synthetic demonstration caregiver; not a real licensed provider.", City = city, ServiceArea = city,
                YearsOfExperience = n == 1 ? 8 : 1 + n % 15,
                HourlyRate = n == 1 ? 280 : 150 + 25 * (n % 14), IsApproved = n != 25
            };
            nurses.Add(profile);
            db.Nurses.Add(profile);
            var skillIds = n == 1 ? care.Select(s => s.RequiredSkillId).ToArray()
                : new[] { care[(n - 1) % care.Length].RequiredSkillId };
            foreach (var skillId in skillIds.Distinct())
                db.NurseSkills.Add(new NurseSkill { NurseProfileId = profile.Id, SkillId = skillId });
        }
        await db.SaveChangesAsync();
        await AddFutureSlotsAsync(db, now);

        var main = patients[0];
        var other = patients[1];
        var members = new List<PatientFamilyMember>();
        for (var p = 0; p < 2; p++)
        {
            for (var i = 1; i <= 3; i++)
            {
                var member = new PatientFamilyMember
                {
                    Id = Key(5000 + p * 10 + i), PatientUserId = patients[p].Id,
                    FullName = $"QA Family {p + 1}-{i}", Relationship = new[] { "Mother", "Father", "Child" }[i - 1],
                    CareNotes = "Fictional care notes for UI testing only."
                };
                members.Add(member);
                db.PatientFamilyMembers.Add(member);
                db.PatientAddresses.Add(new PatientAddress
                {
                    Id = Key(6000 + p * 10 + i), PatientUserId = patients[p].Id, Label = new[] { "Home", "Work", "Family" }[i - 1],
                    City = p == 0 ? "Mansoura" : "Cairo", FullAddress = $"Synthetic QA Street {i}, test building only",
                    BuildingDetails = $"Floor {i}", IsDefault = i == 1,
                    Latitude = p == 0 ? 31.04 : 30.04, Longitude = p == 0 ? 31.37 : 31.24
                });
            }
        }
        await db.SaveChangesAsync();

        // History includes all states; reserve completed visits without reviews for a new review.
        var statuses = new[] { BookingStatus.Pending, BookingStatus.Accepted, BookingStatus.Completed,
            BookingStatus.Cancelled, BookingStatus.InProgress, BookingStatus.Rejected, BookingStatus.Completed,
            BookingStatus.Completed, BookingStatus.Completed, BookingStatus.Completed, BookingStatus.Completed,
            BookingStatus.Completed, BookingStatus.Completed, BookingStatus.Completed, BookingStatus.Completed,
            BookingStatus.Pending, BookingStatus.Accepted, BookingStatus.Accepted, BookingStatus.Cancelled,
            BookingStatus.Pending, BookingStatus.Completed, BookingStatus.Pending, BookingStatus.Accepted,
            BookingStatus.Cancelled, BookingStatus.Completed, BookingStatus.Accepted };
        var bookings = new List<Booking>();
        for (var i = 0; i < statuses.Length; i++)
        {
            var patient = i < 22 ? main : other;
            var ni = i < 6 ? 0 : 1 + (i - 6) % 15;
            var nurse = nurses[ni];
            var service = ni == 0 ? elderly : care[ni % care.Length];
            var status = statuses[i];
            var isFuture = status is BookingStatus.Pending or BookingStatus.Accepted;
            var start = isFuture ? now.Date.AddDays(2 + i).AddHours(18) : now.Date.AddDays(-30 + i).AddHours(12);
            if (status == BookingStatus.InProgress) start = now.AddMinutes(-20);
            var slot = new AvailabilitySlot { Id = Key(8000 + i), NurseProfileId = nurse.Id, StartsAtUtc = start, EndsAtUtc = start.AddHours(1) };
            db.AvailabilitySlots.Add(slot);
            var member = i == 0 ? members[0] : null;
            var booking = new Booking
            {
                Id = Key(7000 + i), PatientUserId = patient.Id, NurseProfileId = nurse.Id,
                CareServiceId = service.Id, AvailabilitySlotId = slot.Id, ServiceAddress = "Synthetic QA home address, not a real patient",
                FamilyMemberId = member?.Id, RecipientFullName = member?.FullName ?? patient.FullName,
                RecipientRelationship = member?.Relationship ?? "Self", CareNotes = "Synthetic visit note",
                PriceAtBooking = service.BasePrice, CreatedAtUtc = now.AddDays(-35).AddHours(i)
            };
            db.Bookings.Add(booking);
            void Audit(string action, Guid actor, int step) => db.AuditEvents.Add(new AuditEvent
            {
                ActorUserId = actor, EntityType = "Booking", EntityId = booking.Id.ToString(), Action = action,
                OccurredAtUtc = booking.CreatedAtUtc.AddMinutes(step)
            });
            Audit("booking.created", patient.Id, 0);
            if (status is BookingStatus.Accepted or BookingStatus.InProgress or BookingStatus.Completed)
            {
                booking.TransitionTo(BookingStatus.Accepted);
                Audit("booking.accepted", nurse.UserId, 1);
            }
            if (status is BookingStatus.InProgress or BookingStatus.Completed)
            {
                booking.TransitionTo(BookingStatus.InProgress);
                Audit("booking.inprogress", nurse.UserId, 2);
            }
            if (status is BookingStatus.Completed or BookingStatus.Cancelled or BookingStatus.Rejected)
            {
                booking.TransitionTo(status);
                Audit($"booking.{status.ToString().ToLowerInvariant()}", status == BookingStatus.Cancelled ? patient.Id : nurse.UserId, 3);
            }
            bookings.Add(booking);
        }
        await db.SaveChangesAsync();
        var reviewNumber = 0;
        foreach (var booking in bookings.Where(b => b.Status == BookingStatus.Completed).Skip(1).Take(9))
        {
            var rating = 1 + reviewNumber % 5;
            var review = NurseReview.Create(booking.Id, booking.PatientUserId, booking.NurseProfileId, rating, "Synthetic private QA review.");
            if (reviewNumber % 2 == 0)
            {
                review.TestimonialText = $"Synthetic public testimonial ({rating}/5).";
                review.TestimonialVersion = Guid.NewGuid();
                review.TestimonialApproved = true;
            }
            db.NurseReviews.Add(review);
            reviewNumber++;
        }

        var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAusB9Y9ZQmcAAAAASUVORK5CYII=");
        for (var i = 0; i < 6; i++)
        {
            var booking = i == 5 ? bookings[22] : bookings[i];
            var conv = new CareConversation { Id = Key(9000 + i), PatientUserId = booking.PatientUserId,
                NurseProfileId = booking.NurseProfileId, BookingId = booking.Id, CreatedAtUtc = now.AddDays(-2) };
            db.CareConversations.Add(conv);
            for (var m = 0; m < 5; m++)
            {
                var msg = new CareMessage { Id = Key(10000 + i * 10 + m), ConversationId = conv.Id,
                    SenderUserId = m % 2 == 0 ? booking.PatientUserId : nurses.Single(n => n.Id == booking.NurseProfileId).UserId,
                    Text = new[] { "Hello, this is a synthetic booking question.", "Your QA appointment is confirmed.", "Thank you, see the sample attachment.", "Synthetic caregiver reply.", "This is only test data." }[m],
                    CreatedAtUtc = now.AddDays(-1).AddMinutes(i * 10 + m),
                    ReadAtUtc = m < 2 ? now.AddHours(-1) : null };
                db.CareMessages.Add(msg);
                if (m == 2)
                    db.CareMessageAttachments.Add(new CareMessageAttachment { Id = Key(11000 + i), ConversationId = conv.Id,
                        MessageId = msg.Id, UploaderUserId = msg.SenderUserId, FileName = "synthetic.png", ContentType = "image/png",
                        Bytes = png, Size = png.Length, CreatedAtUtc = msg.CreatedAtUtc });
            }
            db.Notifications.Add(new UserNotification { Id = Key(12000 + i), RecipientUserId = booking.PatientUserId,
                Title = "QA new message", Message = "Synthetic caregiver message.", ReferenceType = "Conversation",
                ReferenceId = conv.Id, CreatedAtUtc = now.AddMinutes(-i * 3), ReadAtUtc = i % 2 == 0 ? now : null });
        }
        for (var i = 0; i < 8; i++)
        {
            db.CarePosts.Add(new CarePost { Id = Key(13000 + i), Title = $"QA care update {i + 1}",
                Body = "Fictional content for the DareCare demo feed.", AuthorDisplayName = "DareCare QA", PublishedAtUtc = now.AddDays(-i) });
            db.Notifications.Add(new UserNotification { Id = Key(12100 + i), RecipientUserId = main.Id,
                Title = "QA booking update", Message = "Synthetic visit status notification.", ReferenceType = "Booking",
                ReferenceId = bookings[i].Id, CreatedAtUtc = now.AddMinutes(-i), ReadAtUtc = i % 2 == 0 ? now : null });
        }
        for (var i = 0; i < 4; i++)
        {
            var owner = i < 3 ? main : other;
            var ticket = SupportTicket.Create(owner.Id, SupportTicketCategory.Booking, $"QA booking support {i + 1}", bookings[i < 3 ? i : 22].Id);
            if (i == 1) ticket.ChangeStatus(SupportTicketStatus.InProgress);
            if (i == 2) ticket.ChangeStatus(SupportTicketStatus.Resolved);
            db.SupportTickets.Add(ticket);
            db.SupportMessages.Add(SupportMessage.Create(ticket.Id, owner.Id, "Synthetic support request; no real patient data.", false));
            db.PatientCareRequests.Add(new PatientCareRequest { Id = Key(14000 + i), PatientUserId = owner.Id,
                ServiceId = elderly.Id, City = i == 3 ? "Cairo" : "Mansoura", Description = "Synthetic request for a future home care visit.",
                PreferredStartsAtUtc = now.AddDays(5 + i) });
        }
        await db.SaveChangesAsync();
        if (!await users.CheckPasswordAsync(main, password))
            throw new InvalidOperationException("QA seed password verification failed.");
        await tx.CommitAsync();
        Console.WriteLine($"DareCare QA SEED READY: patients={patients.Count}, caregivers={nurses.Count}, bookings={bookings.Count}, reviews={reviewNumber}; synthetic login password verified through Identity.");
    }

    private static async Task AddFutureSlotsAsync(DareCareDbContext db, DateTime now)
    {
        for (var n = 1; n <= 24; n++)
        {
            var id = Key(3000 + n);
            if (!await db.Nurses.AnyAsync(x => x.Id == id && x.IsApproved)) continue;
            var future = await db.AvailabilitySlots.Where(x => x.NurseProfileId == id && x.EndsAtUtc > now)
                .Select(x => new { x.StartsAtUtc, x.EndsAtUtc }).ToListAsync();
            // Add non-overlapping future slots without moving or deleting any booked slot.
            for (var d = 1; d <= 7; d++)
            {
                var start = now.Date.AddDays(d).AddHours(10 + (n % 3));
                var end = start.AddHours(1);
                if (future.Any(x => x.StartsAtUtc < end && x.EndsAtUtc > start)) continue;
                db.AvailabilitySlots.Add(new AvailabilitySlot { NurseProfileId = id, StartsAtUtc = start, EndsAtUtc = end });
            }
        }
    }
}
