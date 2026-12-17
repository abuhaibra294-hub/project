#!/usr/bin/env python3
"""Patient API against an isolated loopback API with synthetic users and files."""
import base64
import os
import re
import secrets
import time
from concurrent.futures import ThreadPoolExecutor
from datetime import datetime, timedelta, timezone
from urllib.error import HTTPError
from urllib.parse import urlencode
from urllib.request import Request, urlopen

from ci_onboarding_booking import BASE, call

PASSWORD = "OnlySynthetic!2026Pwd"
V1 = "/api/v1"
PNG = base64.b64decode(
    "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAusB9Y9ZQmcAAAAASUVORK5CYII=")


def register(role):
    suffix = secrets.token_hex(6)
    email = f"patient-qa-{role}-{suffix}@example.test"
    body = {"fullName": f"API QA {role} {suffix}", "email": email,
            "password": PASSWORD, "phoneNumber": "+201099991111"}
    if role == "nurse":
        body.update(licenseNumber=f"QA-{suffix}", yearsOfExperience=7)
    return call("POST", f"{V1}/auth/register/{role}", body), email


def create_slot(token, hours):
    start = datetime.now(timezone.utc) + timedelta(hours=hours)
    return call("POST", f"{V1}/nurses/me/slots",
                {"startsAt": start.isoformat(), "endsAt": (start + timedelta(hours=1)).isoformat()},
                token, 201)["id"]


def booking(token, nurse, service, slot, **fields):
    payload = {"nurseProfileId": nurse, "careServiceId": service, "availabilitySlotId": slot}
    payload.update(fields)
    return call("POST", f"{V1}/bookings", payload, token, 201)


def raw(method, path, token, expected, payload=None, content_type=None):
    headers = {"Authorization": f"Bearer {token}"}
    if content_type:
        headers["Content-Type"] = content_type
    request = Request(BASE + path, data=payload, method=method, headers=headers)
    try:
        with urlopen(request, timeout=30) as response:
            status, result_headers, data = response.status, response.headers, response.read()
    except HTTPError as error:
        status, result_headers, data = error.code, error.headers, error.read()
    assert status in expected, f"{method} {path}: expected {expected}, received {status}"
    return status, result_headers, data


def upload(path, token, name, content, status):
    import json

    boundary = "darecareqa" + secrets.token_hex(12)
    body = (f'--{boundary}\r\nContent-Disposition: form-data; name="file"; filename="{name}"\r\n'
            f'Content-Type: application/octet-stream\r\n\r\n').encode()
    body += content + f"\r\n--{boundary}--\r\n".encode()
    _, _, response = raw("POST", path, token, {status}, body, f"multipart/form-data; boundary={boundary}")
    return json.loads(response)


def wait_for_reminder(token, visit_id, timeout=70):
    deadline = time.monotonic() + timeout
    while time.monotonic() < deadline:
        items = call("GET", f"{V1}/notifications", token=token)
        if any(n["referenceId"] == visit_id and n["title"] == "Upcoming home-care visit" for n in items):
            return
        time.sleep(2)
    raise AssertionError("A confirmed upcoming booking did not generate its reminder.")


def verify_runtime_routes():
    schema = call("GET", "/openapi/v1.json")
    needed = {
        f"{V1}/bookings/{{id}}/reschedule": {"post"},
        f"{V1}/conversations/{{id}}/messages": {"get", "post"},
        f"{V1}/conversations/{{id}}/attachments": {"post"},
        f"{V1}/conversations/{{id}}/attachments/{{attachmentId}}": {"get"},
        f"{V1}/conversations/{{id}}/read": {"patch"},
        f"{V1}/patients/me/family-members": {"get", "post"},
        f"{V1}/patients/me/notification-preferences": {"get", "put"},
        f"{V1}/auth/email-change/request": {"post"},
        f"{V1}/auth/email-change/confirm": {"post"},
        f"{V1}/nurses/{{nurseId}}/testimonials": {"get"},
        f"{V1}/matching/nurses/questionnaire": {"post"},
        f"{V1}/care-requests": {"post"},
        f"{V1}/posts": {"get"},
        f"{V1}/devices/push-token": {"post"},
        f"{V1}/orders/{{id}}/timeline": {"get"},
        f"{V1}/auth/sign-in-methods": {"get"},
        f"{V1}/auth/google/unlink": {"post"},
        f"{V1}/auth/delete-account": {"post"},
        f"{V1}/auth/apple": {"post"},
        f"{V1}/auth/apple/link": {"post"},
        f"{V1}/auth/apple/unlink": {"post"},
    }
    for path, methods in needed.items():
        assert methods <= set(schema["paths"].get(path, {})), f"Missing runtime operation: {path}"


def verify_chats(patient, outsider, nurse_token, nurse_id, booking_id):
    chat = f"{V1}/conversations"
    assert call("GET", chat, token=outsider)["total"] == 0
    call("POST", chat, {"nurseProfileId": nurse_id, "bookingId": booking_id}, outsider, 404)
    created = call("POST", chat, {"nurseProfileId": nurse_id, "bookingId": booking_id}, patient, 201)
    duplicate = call("POST", chat, {"nurseProfileId": nurse_id, "bookingId": booking_id}, patient)
    assert duplicate["id"] == created["id"] and created["bookingId"] == booking_id
    path = f"{chat}/{created['id']}"
    call("GET", path + "/messages", token=outsider, expected=404)
    call("POST", path + "/messages", {"text": "   "}, patient, 400)

    files = path + "/attachments"
    upload(files, patient, "invalid.png", b"not a PNG", 400)
    attachment_id = None
    if os.getenv("DARECARE_EXPECT_SCANNER") == "1":
        upload(files, patient, "blocked.png", PNG + b"DARECARE_TEST_REJECT", 400)
        file = upload(files, patient, "synthetic.png", PNG, 201)
        attachment_id = file["id"]
        file_url = f"{files}/{attachment_id}"
        raw("GET", file_url, nurse_token, {404})
        raw("GET", file_url, outsider, {404})
        _, headers, content = raw("GET", file_url, patient, {200})
        assert content == PNG and headers["Content-Disposition"].startswith("attachment")
        assert headers["Cache-Control"] == "private, no-store"
        call("POST", path + "/messages", {"attachmentIds": [attachment_id]}, nurse_token, 400)
    else:
        upload(files, patient, "synthetic.png", PNG, 503)

    sent = call("POST", path + "/messages", {"text": "Synthetic visit confirmation",
                "attachmentIds": [attachment_id] if attachment_id else []}, patient, 201)
    if attachment_id:
        _, _, content = raw("GET", f"{files}/{attachment_id}", nurse_token, {200})
        assert content == PNG and sent["attachments"][0]["id"] == attachment_id
        call("POST", path + "/messages", {"attachmentIds": [attachment_id]}, patient, 400)
    inbox = call("GET", chat + "?query=confirmation&pageSize=1", token=nurse_token)
    assert inbox["total"] == 1 and inbox["items"][0]["unreadCount"] == 1
    assert call("GET", path + "/messages", token=nurse_token)["items"][0]["id"] == sent["id"]
    assert call("PATCH", path + "/read", token=nurse_token)["markedRead"] == 1
    assert call("PATCH", path + "/read", token=nurse_token)["markedRead"] == 0
    assert call("GET", chat, token=nurse_token)["items"][0]["unreadCount"] == 0

    call("POST", path + "/messages", {"text": "Synthetic response"}, nurse_token, 201)
    notices = call("GET", f"{V1}/notifications", token=patient)
    assert any(n["referenceType"] == "Conversation" and n["referenceId"] == created["id"] for n in notices)
    return path


def verify_testimonial(patient, admin, nurse_id, booking_id):
    reviews = f"{V1}/reviews/bookings/{booking_id}"
    review = call("POST", reviews, {"rating": 5, "comment": "SYNTHETIC PRIVATE NOTE"}, patient, 201)
    call("POST", reviews, {"rating": 3}, patient, 409)
    public_path = f"{V1}/nurses/{nurse_id}/testimonials"
    assert call("GET", public_path)["total"] == 0
    testimonial = f"{V1}/reviews/{review['id']}/testimonial"

    def status():
        mine = next(r for r in call("GET", f"{V1}/reviews/mine", token=patient) if r["id"] == review["id"])
        single = call("GET", f"{V1}/reviews/{review['id']}", token=patient)
        assert mine["testimonialStatus"] == single["testimonialStatus"]
        return mine["testimonialStatus"]

    assert status() == "None"
    call("PUT", testimonial, {"text": "Approved synthetic text", "consentToPublish": True}, patient, 204)
    pending = call("GET", f"{V1}/reviews/admin/testimonials", token=admin)
    version = next(r["version"] for r in pending["items"] if r["id"] == review["id"])
    call("PUT", testimonial, {"text": "Updated synthetic text", "consentToPublish": True}, patient, 204)
    call("PATCH", testimonial + "/approval", {"approved": True, "version": version}, admin, 409)
    pending = call("GET", f"{V1}/reviews/admin/testimonials", token=admin)
    version = next(r["version"] for r in pending["items"] if r["id"] == review["id"])
    assert status() == "Pending"
    call("PATCH", testimonial + "/approval", {"approved": True, "version": version}, admin, 204)
    assert status() == "Published"
    public = call("GET", public_path)
    assert public["total"] == 1 and public["items"][0]["text"] == "Updated synthetic text"
    assert "SYNTHETIC PRIVATE NOTE" not in str(public)
    call("PUT", testimonial, {"consentToPublish": False}, patient, 204)
    assert status() == "None"
    assert call("GET", public_path)["total"] == 0


def verify_email_change(patient, admin, original_email):
    email = f"verified-new-{secrets.token_hex(5)}@example.test"
    change = f"{V1}/auth/email-change"
    call("POST", change + "/request", {"newEmail": email, "currentPassword": PASSWORD}, patient["accessToken"], 202)
    assert call("GET", f"{V1}/auth/me", token=patient["accessToken"])["email"] == original_email
    outbox = call("GET", f"{V1}/dev/mailbox", token=admin)
    mail = next(message for message in outbox if message["to"] == email)
    code = re.search(r"(?m)^\d{6}$", mail["body"])[0]
    wrong = "000000" if code != "000000" else "111111"
    call("POST", change + "/confirm", {"code": wrong}, patient["accessToken"], 400)
    updated = call("POST", change + "/confirm", {"code": code}, patient["accessToken"])
    assert updated["id"] == patient["userId"] and updated["email"] == email and updated["emailConfirmed"]
    call("GET", f"{V1}/auth/me", token=patient["accessToken"], expected=401)
    call("POST", f"{V1}/auth/refresh", {"refreshToken": patient["refreshToken"]}, expected=401)
    token = updated["session"]["accessToken"]
    call("POST", change + "/confirm", {"code": code}, token, 400)
    assert call("GET", f"{V1}/auth/me", token=token)["email"] == email


def test():
    verify_runtime_routes()
    nurse, _ = register("nurse")
    patient_session, email = register("patient")
    outsider_session, _ = register("patient")
    nurse_token = nurse["accessToken"]
    patient = patient_session["accessToken"]
    outsider = outsider_session["accessToken"]
    admin = call("POST", f"{V1}/auth/login", {
        "email": os.environ["DARECARE_CI_ADMIN_EMAIL"],
        "password": os.environ["DARECARE_CI_ADMIN_PASSWORD"]
    })["accessToken"]
    methods = call("GET", f"{V1}/auth/sign-in-methods", token=patient)
    assert methods["hasPassword"] and not methods["googleLinked"] and not methods["authenticatorEnabled"]
    call("GET", f"{V1}/auth/sign-in-methods", expected=401)
    call("POST", f"{V1}/auth/google/unlink", {"currentPassword": "wrong"}, patient, 401)
    call("POST", f"{V1}/auth/delete-account", {"currentPassword": "wrong"}, patient, 401)
    call("POST", f"{V1}/auth/apple/unlink", {"currentPassword": "wrong"}, patient, 401)
    me = call("GET", f"{V1}/nurses/me", token=nurse_token)
    nurse_id = me["id"]
    service = call("GET", f"{V1}/services")[0]
    skill_id = service["requiredSkillId"]
    suffix = secrets.token_hex(4)
    city = "Synthetic City " + suffix
    call("PUT", f"{V1}/nurses/me", {"bio": "Synthetic caregiver profile", "city": city,
        "serviceArea": city, "yearsOfExperience": 7, "hourlyRate": 300}, nurse_token)
    call("PUT", f"{V1}/nurses/me/skills", {"skillIds": [skill_id]}, nurse_token)
    call("PATCH", f"{V1}/admin/nurses/{nurse_id}/approval", {"approved": True}, admin)
    slots = [create_slot(nurse_token, h) for h in (2, 4, 6, 8, 10, 12)]

    params = urlencode({"city": city, "sort": "top-rated", "pageSize": 1,
        "availableFrom": datetime.now(timezone.utc).isoformat(), "maxHourlyRate": 301})
    cards = call("GET", f"{V1}/nurses/search?{params}")
    assert cards["total"] == 1 and cards["items"][0]["nearestFreeSlot"]
    matches = call("POST", f"{V1}/matching/nurses/questionnaire",
                   {"careType": service["name"], "city": city, "needs": [skill_id]})
    assert any(match["id"] == nurse_id for match in matches["recommendations"])
    call("POST", f"{V1}/matching/nurses/questionnaire", {"careType": "Missing service"}, expected=400)

    family = f"{V1}/patients/me/family-members"
    member = call("POST", family, {"fullName": "Synthetic Family", "relationship": "Mother", "careNotes": "Private"}, patient, 201)
    member_url = f"{family}/{member['id']}"
    call("GET", member_url, token=outsider, expected=404)
    call("PUT", member_url, {"fullName": "Cross account", "relationship": "Mother"}, outsider, 404)
    address_path = f"{V1}/patients/me/addresses"
    address = call("POST", address_path, {"label": "Home", "city": city, "fullAddress": "Synthetic street 42",
        "latitude": 31.0, "longitude": 30.9, "buildingDetails": "Floor 3"}, patient, 201)
    call("POST", address_path, {"label": "Home", "city": city, "fullAddress": "Synthetic street 42",
        "latitude": 31.0}, patient, 400)
    assert call("GET", f"{address_path}/{address['id']}", token=patient)["buildingDetails"] == "Floor 3"
    payload = {"nurseProfileId": nurse_id, "careServiceId": service["id"],
               "availabilitySlotId": slots[0], "serviceAddress": "Synthetic street 42", "familyMemberId": member["id"]}
    call("POST", f"{V1}/bookings", payload, outsider, 400)
    visit = booking(patient, nurse_id, service["id"], slots[0], addressId=address["id"],
                    familyMemberId=member["id"], careNotes="Synthetic visit notes")
    visit_url = f"{V1}/bookings/{visit['id']}"
    assert visit["recipient"]["fullName"] == "Synthetic Family" and visit["priceAtBooking"] == service["basePrice"]
    call("PUT", member_url, {"fullName": "Changed Name", "relationship": "Parent"}, patient)
    assert call("GET", visit_url, token=patient)["recipient"]["fullName"] == "Synthetic Family"
    assert call("GET", visit_url, token=nurse_token)["careNotes"] == "Synthetic visit notes"
    call("GET", visit_url, token=outsider, expected=403)

    call("POST", visit_url + "/accept", token=nurse_token)
    competing = booking(outsider, nurse_id, service["id"], slots[1], serviceAddress="Synthetic street 44")
    reschedule = visit_url + "/reschedule"
    call("POST", reschedule, {"availabilitySlotId": slots[2]}, outsider, 403)
    call("POST", reschedule, {"availabilitySlotId": slots[1]}, patient, 409)

    import json
    contenders = [(reschedule, patient), (f"{V1}/bookings/{competing['id']}/reschedule", outsider)]
    body = json.dumps({"availabilitySlotId": slots[2]}).encode()
    with ThreadPoolExecutor(max_workers=2) as pool:
        results = list(pool.map(lambda pair: raw("POST", pair[0], pair[1], {200, 409},
                                                body, "application/json"), contenders))
    assert sorted(status for status, _, _ in results) == [200, 409], "Double reschedule claimed the same slot"
    if results[0][0] == 200:
        moved = json.loads(results[0][2])
    else:
        moved = call("POST", reschedule, {"availabilitySlotId": slots[3]}, patient)
    assert moved["id"] == visit["id"] and moved["priceAtBooking"] == visit["priceAtBooking"]
    assert moved["status"] == "Pending" and moved["recipient"] == visit["recipient"]
    assert any(s["id"] == slots[0] for s in call("GET", f"{V1}/nurses/{nurse_id}/slots"))
    assert any(e["action"].startswith("booking.rescheduled:") for e in call("GET", visit_url + "/timeline", token=patient))

    chat = verify_chats(patient, outsider, nurse_token, nurse_id, visit["id"])
    prefs = f"{V1}/patients/me/notification-preferences"
    preferences = call("GET", prefs, token=patient)
    assert preferences["visitReminders"] and preferences["messages"] and not preferences["pushEnabled"]
    preferences.update(messages=False, bookingUpdates=False, pushEnabled=True, careTips=True)
    call("PUT", prefs, preferences, patient)
    assert call("GET", prefs, token=patient) == preferences
    count = call("GET", f"{V1}/notifications/unread-count", token=patient)["unreadCount"]
    call("POST", chat + "/messages", {"text": "In-chat only"}, nurse_token, 201)
    call("POST", visit_url + "/accept", token=nurse_token)
    call("POST", visit_url + "/start", token=nurse_token)
    call("POST", visit_url + "/complete", token=nurse_token)
    assert call("GET", f"{V1}/notifications/unread-count", token=patient)["unreadCount"] == count
    verify_testimonial(patient, admin, nurse_id, visit["id"])
    call("PATCH", f"{V1}/notifications/read-all", token=patient)
    assert call("GET", f"{V1}/notifications/unread-count", token=patient)["unreadCount"] == 0

    token_path = f"{V1}/devices/push-token"
    device_request = {"platform": "android", "token": "synthetic-" + suffix}
    call("POST", token_path, device_request, outsider, 409)
    device = call("POST", token_path, device_request, patient, 201)
    assert call("POST", token_path, device_request, patient)["id"] == device["id"]
    outsider_preferences = call("GET", prefs, token=outsider)
    outsider_preferences["pushEnabled"] = True
    call("PUT", prefs, outsider_preferences, outsider)
    call("POST", token_path, device_request, outsider, 409)
    call("DELETE", f"{token_path}/{device['id']}", token=outsider, expected=404)
    call("DELETE", f"{token_path}/{device['id']}", token=patient, expected=204)

    ticket = {"category": "Booking", "subject": "Synthetic booking question",
              "message": "Synthetic ticket body for this visit.", "bookingId": visit["id"]}
    call("POST", f"{V1}/support/tickets", ticket, outsider, 400)
    saved = call("POST", f"{V1}/support/tickets", ticket, patient, 201)
    assert call("GET", f"{V1}/support/tickets/{saved['id']}", token=patient)["bookingId"] == visit["id"]
    care = call("POST", f"{V1}/care-requests", {"city": city, "description": "Synthetic future care request",
        "serviceId": service["id"]}, patient, 201)
    assert care["status"] == "Pending"
    post = {"title": "Synthetic update " + suffix, "body": "Synthetic public content for API verification.", "notifyCareTip": True}
    call("POST", f"{V1}/posts", post, patient, 403)
    published = call("POST", f"{V1}/posts", post, admin, 201)
    assert any(p["id"] == published["id"] for p in call("GET", f"{V1}/posts")["items"])

    assert any(n["referenceType"] == "Post" and n["referenceId"] == published["id"]
               for n in call("GET", f"{V1}/notifications", token=patient))
    assert all(n["referenceId"] != published["id"]
               for n in call("GET", f"{V1}/notifications", token=outsider))

    if os.getenv("DARECARE_TEST_REMINDERS") == "1":
        reminder_visit = booking(patient, nurse_id, service["id"], slots[4], serviceAddress="Synthetic address 48")
        call("POST", f"{V1}/bookings/{reminder_visit['id']}/accept", token=nurse_token)
        wait_for_reminder(patient, reminder_visit["id"])
        print("PASS scheduled in-app reminder")
    if os.getenv("DARECARE_TEST_EMAIL_CHANGE") == "1":
        verify_email_change(patient_session, admin, email)
        print("PASS verified email change and former session revocation")
    print("PASS Patient API real HTTP: runtime routes, discovery, family and address isolation, booking race, "
          "private chat and attachments, preferences, testimonials, devices, support and posts")


if __name__ == "__main__":
    test()
