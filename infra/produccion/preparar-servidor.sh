#!/usr/bin/env bash
# Prepara un Ubuntu 24.04 LTS recién creado (Contabo Cloud VPS) para Logística & Movilidad.
# Se corre UNA vez como root, pero es idempotente: lo que ya está hecho no se toca y se puede repetir.
#
#   sudo bash preparar-servidor.sh                       # usa las llaves de /root/.ssh/authorized_keys
#   sudo bash preparar-servidor.sh --llave ~/mi-llave.pub
#
# Hace:
#   - Usuario "despliegue" con sudo y llave SSH (la misma de root, o la de --llave).
#   - SSH solo con llave: sin contraseña y sin login de root. El puerto 22 se queda.
#   - ufw: solo 22, 80 y 443. fail2ban para SSH. unattended-upgrades de seguridad.
#   - Docker Engine + plugin compose desde el repositorio oficial de Docker.
#   - Zona horaria America/Bogota y NTP. Swap de 2 GB.
#   - age y rclone para los respaldos; /etc/logistica (secretos) y /opt/logistica (repositorio).
#
# Para no dejarlo a uno por fuera: si "despliegue" no queda con una llave SSH, NO se apaga el login de
# root ni el de contraseña. Antes de cerrar la sesión de root, pruebe en OTRA terminal: ssh despliegue@IP
set -euo pipefail

USUARIO=despliegue
ZONA=America/Bogota
SWAP=/swapfile
SWAP_TAMANO=2G
LLAVE=""

while (( $# )); do
  case "$1" in
    --llave) LLAVE="$2"; shift 2 ;;
    -h|--help) sed -n '2,20p' "$0"; exit 0 ;;
    *) echo "Opción desconocida: $1" >&2; exit 2 ;;
  esac
done

if [[ $EUID -ne 0 ]]; then
  echo "Corra este script como root (sudo bash $0)." >&2
  exit 1
fi
# shellcheck source=/dev/null
. /etc/os-release
if [[ "${ID:-}" != ubuntu || "${VERSION_ID:-}" != "24.04" ]]; then
  echo "Este script es para Ubuntu 24.04 (encontrado: ${PRETTY_NAME:-desconocido})." >&2
  exit 1
fi

export DEBIAN_FRONTEND=noninteractive
hecho=()
ya=()
avisos=()
marca() { hecho+=("$1"); echo "  [hecho] $1"; }
igual() { ya+=("$1"); echo "  [ya estaba] $1"; }

# Escribe un archivo solo si el contenido cambia. Devuelve 0 si lo cambió.
escribir_si_cambia() { # escribir_si_cambia <ruta> <modo> (contenido por stdin)
  local ruta="$1" modo="$2" nuevo
  nuevo="$(cat)"
  if [[ -f "$ruta" ]] && [[ "$(cat "$ruta")" == "$nuevo" ]]; then
    return 1
  fi
  install -D -m "$modo" /dev/null "$ruta"
  printf '%s\n' "$nuevo" >"$ruta"
  return 0
}

echo "== Paquetes del sistema"
apt-get update -qq
faltan=()
for p in ufw fail2ban unattended-upgrades ca-certificates curl gnupg git age rclone; do
  dpkg -s "$p" >/dev/null 2>&1 || faltan+=("$p")
done
if (( ${#faltan[@]} )); then
  apt-get install -y -qq "${faltan[@]}" >/dev/null
  marca "instalados: ${faltan[*]}"
else
  igual "paquetes base"
fi

echo "== Zona horaria y NTP"
if [[ "$(timedatectl show -p Timezone --value)" != "$ZONA" ]]; then
  timedatectl set-timezone "$ZONA"
  marca "zona horaria $ZONA"
else
  igual "zona horaria $ZONA"
fi
if [[ "$(timedatectl show -p NTP --value)" != "yes" ]]; then
  timedatectl set-ntp true
  marca "NTP activado"
else
  igual "NTP activado"
fi

echo "== Swap de $SWAP_TAMANO"
if grep -qx "$SWAP" <<<"$(swapon --show=NAME --noheadings)"; then
  igual "swap $SWAP"
else
  if [[ ! -f "$SWAP" ]]; then
    fallocate -l "$SWAP_TAMANO" "$SWAP"
    chmod 600 "$SWAP"
    mkswap "$SWAP" >/dev/null
  fi
  swapon "$SWAP"
  grep -q "^$SWAP " /etc/fstab || echo "$SWAP none swap sw 0 0" >>/etc/fstab
  marca "swap $SWAP ($SWAP_TAMANO)"
fi
if escribir_si_cambia /etc/sysctl.d/90-logistica.conf 644 <<'EOF'
# Usar la swap solo cuando haga falta (PostgreSQL y la API prefieren la RAM).
vm.swappiness = 10
EOF
then
  sysctl -q --system
  marca "vm.swappiness=10"
else
  igual "vm.swappiness=10"
fi

echo "== Actualizaciones automáticas de seguridad"
if escribir_si_cambia /etc/apt/apt.conf.d/20auto-upgrades 644 <<'EOF'
APT::Periodic::Update-Package-Lists "1";
APT::Periodic::Unattended-Upgrade "1";
APT::Periodic::AutocleanInterval "7";
EOF
then
  marca "unattended-upgrades (solo el origen de seguridad, como trae Ubuntu)"
else
  igual "unattended-upgrades"
fi
systemctl enable --now unattended-upgrades >/dev/null 2>&1 || true

echo "== Docker Engine (repositorio oficial)"
if ! command -v docker >/dev/null || ! docker compose version >/dev/null 2>&1; then
  install -m 0755 -d /etc/apt/keyrings
  if [[ ! -s /etc/apt/keyrings/docker.asc ]]; then
    curl -fsSL https://download.docker.com/linux/ubuntu/gpg -o /etc/apt/keyrings/docker.asc
    chmod a+r /etc/apt/keyrings/docker.asc
  fi
  echo "deb [arch=$(dpkg --print-architecture) signed-by=/etc/apt/keyrings/docker.asc] https://download.docker.com/linux/ubuntu ${VERSION_CODENAME} stable" \
    >/etc/apt/sources.list.d/docker.list
  apt-get update -qq
  apt-get install -y -qq docker-ce docker-ce-cli containerd.io docker-buildx-plugin docker-compose-plugin >/dev/null
  marca "Docker $(docker --version | cut -d' ' -f3 | tr -d ,) y compose $(docker compose version --short)"
else
  igual "Docker $(docker --version | cut -d' ' -f3 | tr -d ,)"
fi
if escribir_si_cambia /etc/docker/daemon.json 644 <<'EOF'
{
  "log-driver": "json-file",
  "log-opts": { "max-size": "10m", "max-file": "5" },
  "live-restore": true
}
EOF
then
  systemctl restart docker
  marca "daemon.json (logs con tope, live-restore)"
else
  igual "daemon.json"
fi
systemctl enable --now docker >/dev/null 2>&1

echo "== Usuario $USUARIO"
if id "$USUARIO" >/dev/null 2>&1; then
  igual "usuario $USUARIO"
else
  adduser --disabled-password --gecos "" "$USUARIO" >/dev/null
  marca "usuario $USUARIO"
fi
for g in sudo docker; do
  if [[ " $(id -nG "$USUARIO") " == *" $g "* ]]; then
    igual "$USUARIO en el grupo $g"
  else
    usermod -aG "$g" "$USUARIO"
    marca "$USUARIO en el grupo $g"
  fi
done
# Sin contraseña (solo llave SSH), así que sudo no puede pedirla. Estar en el grupo docker ya equivale a
# ser root; si prefiere que sudo pida contraseña: passwd despliegue && rm /etc/sudoers.d/despliegue
if escribir_si_cambia /etc/sudoers.d/$USUARIO 440 <<EOF
$USUARIO ALL=(ALL) NOPASSWD:ALL
EOF
then
  visudo -cf /etc/sudoers.d/$USUARIO >/dev/null
  marca "sudo para $USUARIO"
else
  igual "sudo para $USUARIO"
fi

echo "== Llave SSH de $USUARIO"
home_usuario="$(getent passwd "$USUARIO" | cut -d: -f6)"
llaves="$home_usuario/.ssh/authorized_keys"
install -d -m 700 -o "$USUARIO" -g "$USUARIO" "$home_usuario/.ssh"
touch "$llaves"
origen=""
if [[ -n "$LLAVE" ]]; then
  origen="$LLAVE"
elif [[ -s /root/.ssh/authorized_keys ]]; then
  origen=/root/.ssh/authorized_keys
fi
agregadas=0
if [[ -n "$origen" ]]; then
  while IFS= read -r linea; do
    [[ "$linea" =~ ^(ssh-|ecdsa-|sk-) ]] || continue
    if ! grep -qxF "$linea" "$llaves"; then
      echo "$linea" >>"$llaves"
      agregadas=$((agregadas + 1))
    fi
  done <"$origen"
fi
chown "$USUARIO:$USUARIO" "$llaves"
chmod 600 "$llaves"
if (( agregadas )); then marca "$agregadas llave(s) SSH para $USUARIO"; else igual "llaves SSH de $USUARIO"; fi
tiene_llave=0
grep -qE '^(ssh-|ecdsa-|sk-)' "$llaves" && tiene_llave=1

echo "== SSH"
if (( tiene_llave )); then
  if escribir_si_cambia /etc/ssh/sshd_config.d/10-logistica.conf 644 <<EOF
# Logística & Movilidad: solo llave SSH, sin root. Este archivo se lee antes que 50-cloud-init.conf,
# y en sshd gana el primer valor que aparece.
PermitRootLogin no
PasswordAuthentication no
KbdInteractiveAuthentication no
PubkeyAuthentication yes
AuthenticationMethods publickey
MaxAuthTries 3
LoginGraceTime 30
X11Forwarding no
AllowUsers $USUARIO
EOF
  then
    sshd -t
    systemctl reload ssh
    marca "SSH sin contraseña y sin root (solo $USUARIO)"
  else
    igual "SSH endurecido"
  fi
else
  avisos+=("$USUARIO NO tiene llave SSH: no se apagó el login de root ni el de contraseña. Corra de nuevo con --llave <archivo.pub>.")
fi

echo "== Firewall (ufw)"
cambios_ufw=0
for regla in 22/tcp 80/tcp 443/tcp 443/udp; do
  if ! grep -qE "^${regla}[[:space:]]+ALLOW" <<<"$(ufw status)"; then
    ufw allow "$regla" >/dev/null
    cambios_ufw=1
  fi
done
ufw default deny incoming >/dev/null
ufw default allow outgoing >/dev/null
if ! grep -q "Status: active" <<<"$(ufw status)"; then
  ufw --force enable >/dev/null
  cambios_ufw=1
fi
if (( cambios_ufw )); then marca "ufw: solo 22, 80 y 443 (443/udp para HTTP/3)"; else igual "ufw"; fi

echo "== fail2ban (SSH)"
if escribir_si_cambia /etc/fail2ban/jail.d/logistica-sshd.local 644 <<'EOF'
[sshd]
enabled  = true
backend  = systemd
port     = 22
maxretry = 5
findtime = 10m
bantime  = 1h
EOF
then
  systemctl restart fail2ban
  marca "fail2ban para SSH (5 intentos, 1 h)"
else
  igual "fail2ban"
fi
systemctl enable --now fail2ban >/dev/null 2>&1

echo "== Carpetas de la aplicación"
if [[ ! -d /etc/logistica ]]; then
  install -d -m 750 -o root -g docker /etc/logistica
  marca "/etc/logistica"
else
  igual "/etc/logistica"
fi
if [[ ! -d /opt/logistica ]]; then
  install -d -m 755 -o "$USUARIO" -g "$USUARIO" /opt/logistica
  marca "/opt/logistica (aquí va el repositorio)"
else
  igual "/opt/logistica"
fi

echo
echo "================ Resumen ================"
echo "Hecho ahora (${#hecho[@]}):"
for h in "${hecho[@]}"; do echo "  - $h"; done
echo "Ya estaba (${#ya[@]}):"
for h in "${ya[@]}"; do echo "  - $h"; done
echo "Estado:"
echo "  - Hora: $(date '+%Y-%m-%d %H:%M %Z')  NTP sincronizado: $(timedatectl show -p NTPSynchronized --value)"
echo "  - Swap: $(swapon --show=NAME,SIZE --noheadings | tr '\n' ' ')"
echo "  - Docker: $(docker --version 2>/dev/null)  /  $(docker compose version 2>/dev/null)"
echo "  - ufw: $(ufw status | grep -cE 'ALLOW') reglas permitidas"
echo "  - fail2ban: $(fail2ban-client status sshd 2>/dev/null | grep -i 'currently banned' | xargs || echo 'sin datos')"
if (( ${#avisos[@]} )); then
  echo "AVISOS:"
  for a in "${avisos[@]}"; do echo "  ! $a"; done
  exit 1
fi
echo "Siguiente: en OTRA terminal pruebe  ssh $USUARIO@<IP>  antes de cerrar esta sesión."
