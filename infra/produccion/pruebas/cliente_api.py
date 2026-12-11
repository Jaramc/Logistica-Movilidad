#!/usr/bin/env python3
"""Cliente mínimo de la API para las pruebas locales del despliegue (solo biblioteca estándar).

Habla con Caddy por HTTPS como lo haría el navegador: cookie de sesión __Host-, token antiforgery en
X-XSRF-TOKEN y 2FA TOTP. El estado (correo, contraseña y clave TOTP de la cuenta de PRUEBA) se guarda en
un archivo fuera del repositorio con permisos 600.

  cliente_api.py --url https://localhost:8443 --estado E activar-admin --email X --password-temporal Y
  cliente_api.py --url ... --estado E aprobar --viaje 1001
  cliente_api.py --url ... --estado E expediente --viaje 1001 --salida exp.pdf
  cliente_api.py --url ... --estado E sesion
"""
from __future__ import annotations

import argparse
import base64
import hashlib
import hmac
import json
import os
import secrets
import ssl
import struct
import sys
import time
import urllib.error
import urllib.parse
import urllib.request
import uuid


def totp(clave_base32: str, paso: int) -> str:
    clave = base64.b32decode(clave_base32.replace(" ", "").upper() + "=" * (-len(clave_base32.replace(" ", "")) % 8))
    digest = hmac.new(clave, struct.pack(">Q", paso), hashlib.sha1).digest()
    desplazamiento = digest[-1] & 0x0F
    numero = struct.unpack(">I", digest[desplazamiento:desplazamiento + 4])[0] & 0x7FFFFFFF
    return f"{numero % 1_000_000:06d}"


class Cliente:
    def __init__(self, url: str):
        self.url = url.rstrip("/")
        self.cookies: dict[str, str] = {}
        # Caddy usa su CA interna con DOMINIO=localhost: en estas pruebas no se valida el certificado.
        self.ssl = ssl.create_default_context()
        self.ssl.check_hostname = False
        self.ssl.verify_mode = ssl.CERT_NONE

    def pedir(self, metodo: str, ruta: str, cuerpo: object | None = None, idempotente: bool = False) -> tuple[int, dict, bytes]:
        datos = None if cuerpo is None else json.dumps(cuerpo).encode()
        encabezados = {"Accept": "application/json, application/pdf"}
        if datos is not None:
            encabezados["Content-Type"] = "application/json"
        if metodo != "GET" and "XSRF-TOKEN" in self.cookies:
            encabezados["X-XSRF-TOKEN"] = urllib.parse.unquote(self.cookies["XSRF-TOKEN"])
        if idempotente:
            encabezados["Idempotency-Key"] = str(uuid.uuid4())
        if self.cookies:
            encabezados["Cookie"] = "; ".join(f"{k}={v}" for k, v in self.cookies.items())
        peticion = urllib.request.Request(self.url + ruta, data=datos, method=metodo, headers=encabezados)
        try:
            respuesta = urllib.request.urlopen(peticion, context=self.ssl, timeout=60)
            estado, cabeceras, contenido = respuesta.status, respuesta.headers, respuesta.read()
        except urllib.error.HTTPError as e:
            estado, cabeceras, contenido = e.code, e.headers, e.read()
        for linea in cabeceras.get_all("Set-Cookie") or []:
            nombre, _, resto = linea.partition("=")
            valor = resto.split(";", 1)[0]
            if valor:
                self.cookies[nombre.strip()] = valor
            else:
                self.cookies.pop(nombre.strip(), None)
        return estado, dict(cabeceras), contenido

    def exigir(self, metodo: str, ruta: str, cuerpo: object | None = None, esperado: int = 200, idempotente: bool = False) -> bytes:
        estado, _, contenido = self.pedir(metodo, ruta, cuerpo, idempotente)
        if estado != esperado:
            raise SystemExit(f"{metodo} {ruta}: {estado} (se esperaba {esperado}): {contenido[:3000].decode(errors='replace')}")
        return contenido


def leer_estado(ruta: str) -> dict:
    with open(ruta, encoding="utf-8") as f:
        return json.load(f)


def guardar_estado(ruta: str, estado: dict) -> None:
    descriptor = os.open(ruta, os.O_WRONLY | os.O_CREAT | os.O_TRUNC, 0o600)
    with os.fdopen(descriptor, "w", encoding="utf-8") as f:
        json.dump(estado, f)


def codigo_nuevo(estado: dict, ruta_estado: str) -> str:
    """La API no acepta dos veces el mismo time-step: se espera al siguiente si hace falta."""
    while True:
        paso = int(time.time()) // 30
        if paso > estado.get("ultimo_paso", 0):
            estado["ultimo_paso"] = paso
            guardar_estado(ruta_estado, estado)
            return totp(estado["clave"], paso)
        time.sleep(1)


def iniciar_sesion(cliente: Cliente, estado: dict, ruta_estado: str) -> None:
    cliente.exigir("GET", "/api/auth/antiforgery", esperado=204)
    respuesta = json.loads(cliente.exigir("POST", "/api/auth/login", {"email": estado["email"], "password": estado["password"]}))
    if not respuesta.get("requiere2fa"):
        raise SystemExit("La cuenta no pidió el segundo factor.")
    cliente.exigir("POST", "/api/auth/login-2fa", {"codigo": codigo_nuevo(estado, ruta_estado)})


def activar_admin(a: argparse.Namespace) -> None:
    c = Cliente(a.url)
    c.exigir("GET", "/api/auth/antiforgery", esperado=204)
    respuesta = json.loads(c.exigir("POST", "/api/auth/login", {"email": a.email, "password": a.password_temporal}))
    if respuesta.get("requiere2fa"):
        raise SystemExit("El administrador ya tiene 2FA: no es una base nueva.")
    configuracion = json.loads(c.exigir("POST", "/api/auth/2fa/configurar"))
    estado = {"email": a.email, "clave": configuracion["clave"].replace(" ", ""), "ultimo_paso": 0}
    guardar_estado(a.estado, estado)
    c.exigir("POST", "/api/auth/2fa/verificar", {"codigo": codigo_nuevo(estado, a.estado)})
    nueva = "Prueba-" + secrets.token_hex(12)
    c.exigir("POST", "/api/auth/cambiar-password", {"passwordActual": a.password_temporal, "passwordNueva": nueva}, esperado=204)
    estado = leer_estado(a.estado)
    estado["password"] = nueva
    guardar_estado(a.estado, estado)
    yo = json.loads(c.exigir("GET", "/api/auth/me"))
    print(f"Administrador activo con 2FA: {yo.get('email')} roles={yo.get('roles')}")


def sesion(a: argparse.Namespace) -> None:
    estado = leer_estado(a.estado)
    c = Cliente(a.url)
    iniciar_sesion(c, estado, a.estado)
    yo = json.loads(c.exigir("GET", "/api/auth/me"))
    print(f"Login + 2FA correcto: {yo.get('email')}")


def aprobar(a: argparse.Namespace) -> None:
    estado = leer_estado(a.estado)
    c = Cliente(a.url)
    iniciar_sesion(c, estado, a.estado)
    # Como un revisor: decide las alertas abiertas (aceptar) antes de aprobar.
    alertas = json.loads(c.exigir("GET", f"/api/viajes/{a.viaje}/alertas"))["alertas"]
    for alerta in alertas:
        if alerta["estado"] in ("Aceptada", "Rechazada", "Resuelta"):
            continue
        c.exigir("POST", f"/api/viajes/{a.viaje}/alertas/{alerta['id']}/decidir",
                 {"decision": "Aceptar", "comentario": "Prueba de despliegue", "version": alerta["version"]}, idempotente=True)
        print(f"Alerta {alerta['codigo']} aceptada")
    detalle = json.loads(c.exigir("POST", f"/api/viajes/{a.viaje}/aprobar", {"justificacion": "Prueba de despliegue"}, idempotente=True))
    print(f"Viaje {a.viaje} aprobado: estado={detalle.get('viaje', detalle).get('estado', '?') if isinstance(detalle, dict) else '?'}")


def expediente(a: argparse.Namespace) -> None:
    estado = leer_estado(a.estado)
    c = Cliente(a.url)
    iniciar_sesion(c, estado, a.estado)
    pdf = c.exigir("GET", f"/api/viajes/{a.viaje}/expediente.pdf")
    if not pdf.startswith(b"%PDF-"):
        raise SystemExit("El expediente no es un PDF.")
    verificacion = json.loads(c.exigir("GET", f"/api/viajes/{a.viaje}/expediente/verificar"))
    if not (verificacion.get("coincide") and verificacion.get("pdfCoincide")):
        raise SystemExit(f"La verificación del expediente falló: {verificacion}")
    if a.salida:
        with open(a.salida, "wb") as f:
            f.write(pdf)
    print(f"Expediente del viaje {a.viaje}: {len(pdf)} bytes, sha256={hashlib.sha256(pdf).hexdigest()}, verificado")


def main() -> None:
    p = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    p.add_argument("--url", required=True)
    p.add_argument("--estado", required=True, help="archivo JSON (600) con la cuenta de prueba")
    sub = p.add_subparsers(dest="accion", required=True)
    s = sub.add_parser("activar-admin")
    s.add_argument("--email", required=True)
    s.add_argument("--password-temporal", required=True)
    s.set_defaults(f=activar_admin)
    s = sub.add_parser("sesion")
    s.set_defaults(f=sesion)
    s = sub.add_parser("aprobar")
    s.add_argument("--viaje", type=int, required=True)
    s.set_defaults(f=aprobar)
    s = sub.add_parser("expediente")
    s.add_argument("--viaje", type=int, required=True)
    s.add_argument("--salida")
    s.set_defaults(f=expediente)
    a = p.parse_args()
    a.f(a)


if __name__ == "__main__":
    try:
        main()
    except KeyboardInterrupt:
        sys.exit(130)
