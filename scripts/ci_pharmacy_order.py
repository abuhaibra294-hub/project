#!/usr/bin/env python3
"""Prescription to delivery over real HTTP on an isolated loopback API.

Needs the Development mailbox, because pharmacies set their password from an invitation email.
"""
import json
import os
import re
import secrets

from ci_onboarding_booking import call
from ci_patient_api import PASSWORD, PNG, V1, raw, register


def invite_pharmacy(admin):
    suffix = secrets.token_hex(5)
    email = f"pharmacy-qa-{suffix}@example.test"
    profile = call("POST", f"{V1}/admin/pharmacies", {"email": email, "contactName": "Synthetic Pharmacist",
        "phoneNumber": "+201099991111", "businessName": f"Synthetic Pharmacy {suffix}",
        "licenseNumber": f"QA-PH-{suffix}", "city": "Cairo", "address": "Synthetic pharmacy street"}, admin, 201)
    mail = next(m for m in call("GET", f"{V1}/dev/mailbox", token=admin) if m["to"] == email)
    code = re.search(r"code:\s*(\S+)", mail["body"])[1]
    call("POST", f"{V1}/auth/reset-password", {"email": email, "code": code, "newPassword": PASSWORD})
    token = call("POST", f"{V1}/auth/login", {"email": email, "password": PASSWORD})["accessToken"]
    call("PATCH", f"{V1}/admin/pharmacies/{profile['id']}/approval", {"approved": True}, admin)
    return token, profile


def quoted_order(patient, pharmacy, profile):
    boundary = "darecareqa" + secrets.token_hex(12)
    body = (f'--{boundary}\r\nContent-Disposition: form-data; name="PharmacyProfileId"\r\n\r\n{profile["id"]}\r\n'
            f'--{boundary}\r\nContent-Disposition: form-data; name="File"; filename="rx.png"\r\n'
            f'Content-Type: image/png\r\n\r\n').encode() + PNG + f"\r\n--{boundary}--\r\n".encode()
    _, _, data = raw("POST", f"{V1}/prescriptions", patient, {201}, body, f"multipart/form-data; boundary={boundary}")
    prescription = json.loads(data)
    order = call("POST", f"{V1}/orders/prescriptions/{prescription['id']}/quote", {"amount": 285}, pharmacy, 201)
    return f"{V1}/orders/{order['id']}", order["id"]


def test():
    patient = register("patient")[0]["accessToken"]
    outsider = register("patient")[0]["accessToken"]
    admin = call("POST", f"{V1}/auth/login", {"email": os.environ["DARECARE_CI_ADMIN_EMAIL"],
        "password": os.environ["DARECARE_CI_ADMIN_PASSWORD"]})["accessToken"]
    pharmacy, profile = invite_pharmacy(admin)
    addresses = f"{V1}/patients/me/addresses"
    home = {"label": "Home", "city": "Cairo", "fullAddress": "Synthetic street 42", "buildingDetails": "Floor 3"}
    own = call("POST", addresses, home, patient, 201)["id"]
    foreign = call("POST", addresses, home, outsider, 201)["id"]

    url, order_id = quoted_order(patient, pharmacy, profile)
    call("POST", url + "/confirm", {"addressId": foreign}, patient, 400)
    call("POST", url + "/confirm", {"addressId": foreign}, outsider, 403)
    confirmed = call("POST", url + "/confirm", {"addressId": own}, patient)
    assert confirmed["deliveryAddress"] == "Cairo - Synthetic street 42 - Floor 3"
    call("POST", url + "/confirm", {"addressId": own}, patient, 409)
    inbox = next(o for o in call("GET", f"{V1}/orders/inbox", token=pharmacy) if o["id"] == order_id)
    assert inbox["deliveryAddress"] == confirmed["deliveryAddress"]
    for step in ("prepare", "dispatch", "deliver"):
        call("POST", f"{url}/{step}", token=pharmacy)
    mine = next(o for o in call("GET", f"{V1}/orders/mine", token=patient) if o["id"] == order_id)
    assert mine["status"] == "Delivered" and mine["pharmacy"] == profile["businessName"]
    steps = call("GET", url + "/timeline", token=patient)
    assert [s["action"] for s in steps] == ["order.quoted", "order.confirmed", "order.preparing",
                                            "order.outfordelivery", "order.delivered"]
    assert all(s["occurredAtUtc"] for s in steps)
    call("GET", url + "/timeline", token=outsider, expected=403)
    call("GET", url + "/timeline", expected=401)

    # Clients released before delivery addresses confirm with no request body.
    legacy, _ = quoted_order(patient, pharmacy, profile)
    assert call("POST", legacy + "/confirm", token=patient)["deliveryAddress"] is None
    print("PASS pharmacy order: owned delivery address, private timeline and body-less confirm")


if __name__ == "__main__":
    test()
