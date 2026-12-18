#define _GNU_SOURCE
#include <stdio.h>
#include <stdlib.h>
#include <stdint.h>
#include <string.h>
#include <unistd.h>
#include <errno.h>
#include <time.h>
#include <poll.h>
#include <fcntl.h>
#include <syslog.h>
#include <sys/socket.h>
#include <sys/un.h>
#include <arpa/inet.h>
#include <security/pam_modules.h>
#include <security/pam_ext.h>

#define DEFAULT_SOCKET_PATH "/run/tether/auth.sock"
#define DEFAULT_TIMEOUT_SEC 3
#define MAX_TIMEOUT_SEC 30
#define MAX_BUFFER_SIZE 4096

static void secure_clean(void *p, size_t len)
{
    if (p == NULL || len == 0) return;
    volatile unsigned char *v = (volatile unsigned char *)p;
    while (len--) {
        *v++ = 0;
    }
}

static long long monotonic_ms(void)
{
    struct timespec ts;
    if (clock_gettime(CLOCK_MONOTONIC, &ts) != 0) return 0;
    return (long long)ts.tv_sec * 1000LL + (long long)(ts.tv_nsec / 1000000L);
}

static int remaining_ms(long long deadline_ms)
{
    long long now = monotonic_ms();
    long long rem = deadline_ms - now;
    if (rem <= 0) return 0;
    if (rem > 0x7fffffff) return 0x7fffffff;
    return (int)rem;
}

static int wait_fd(int fd, short events, long long deadline_ms)
{
    for (;;) {
        int rem = remaining_ms(deadline_ms);
        if (rem <= 0) return -1;
        struct pollfd pfd;
        pfd.fd = fd;
        pfd.events = events;
        pfd.revents = 0;
        int r = poll(&pfd, 1, rem);
        if (r < 0) {
            if (errno == EINTR) continue;
            return -1;
        }
        if (r == 0) return -1;
        if (pfd.revents & (POLLERR | POLLNVAL | POLLHUP)) {
            if (pfd.revents & (events | POLLIN)) return 0;
            return -1;
        }
        if (pfd.revents & events) return 0;
    }
}

static int json_escape_string(const char *src, char *dst, size_t dst_size)
{
    if (!src || !dst || dst_size == 0) return -1;
    size_t d = 0;
    for (size_t s = 0; src[s] != '\0'; s++) {
        unsigned char c = (unsigned char)src[s];
        if (c == '"' || c == '\\') {
            if (d + 2 >= dst_size) return -1;
            dst[d++] = '\\';
            dst[d++] = (char)c;
        } else if (c == '\b') {
            if (d + 2 >= dst_size) return -1;
            dst[d++] = '\\'; dst[d++] = 'b';
        } else if (c == '\f') {
            if (d + 2 >= dst_size) return -1;
            dst[d++] = '\\'; dst[d++] = 'f';
        } else if (c == '\n') {
            if (d + 2 >= dst_size) return -1;
            dst[d++] = '\\'; dst[d++] = 'n';
        } else if (c == '\r') {
            if (d + 2 >= dst_size) return -1;
            dst[d++] = '\\'; dst[d++] = 'r';
        } else if (c == '\t') {
            if (d + 2 >= dst_size) return -1;
            dst[d++] = '\\'; dst[d++] = 't';
        } else if (c < 32) {
            if (d + 6 >= dst_size) return -1;
            int n = snprintf(dst + d, dst_size - d, "\\u%04x", c);
            if (n < 0 || (size_t)n >= dst_size - d) return -1;
            d += (size_t)n;
        } else {
            if (d + 1 >= dst_size) return -1;
            dst[d++] = (char)c;
        }
    }
    if (d >= dst_size) return -1;
    dst[d] = '\0';
    return (int)d;
}

static int write_all(int fd, const void *buf, size_t len, long long deadline_ms)
{
    const char *p = (const char *)buf;
    while (len > 0) {
        if (wait_fd(fd, POLLOUT, deadline_ms) < 0) return -1;
        ssize_t n = send(fd, p, len, MSG_NOSIGNAL);
        if (n < 0) {
            if (errno == EINTR || errno == EAGAIN || errno == EWOULDBLOCK) continue;
            return -1;
        }
        if (n == 0) return -1;
        p += n;
        len -= (size_t)n;
    }
    return 0;
}

static int read_all(int fd, void *buf, size_t len, long long deadline_ms)
{
    char *p = (char *)buf;
    while (len > 0) {
        if (wait_fd(fd, POLLIN, deadline_ms) < 0) return -1;
        ssize_t n = recv(fd, p, len, 0);
        if (n < 0) {
            if (errno == EINTR || errno == EAGAIN || errno == EWOULDBLOCK) continue;
            return -1;
        }
        if (n == 0) return -1;
        p += n;
        len -= (size_t)n;
    }
    return 0;
}

/* ---- Minimal strict top-level JSON reader ---- */

static void skip_ws(const char **p)
{
    while (**p == ' ' || **p == '\t' || **p == '\r' || **p == '\n') (*p)++;
}

/* Parse and skip a JSON string starting at opening quote; optionally copy decoded-ish content. */
static int skip_string(const char **p)
{
    if (**p != '"') return -1;
    (*p)++;
    while (**p != '\0') {
        unsigned char c = (unsigned char)**p;
        if (c == '"') {
            (*p)++;
            return 0;
        }
        if (c < 0x20) return -1;
        if (c == '\\') {
            (*p)++;
            char esc = **p;
            if (esc == '\0') return -1;
            if (esc == 'u') {
                for (int i = 0; i < 4; i++) {
                    (*p)++;
                    unsigned char h = (unsigned char)**p;
                    if (!((h >= '0' && h <= '9') || (h >= 'a' && h <= 'f') || (h >= 'A' && h <= 'F'))) return -1;
                }
            } else if (strchr("\"\\/bfnrt", esc) == NULL) {
                return -1;
            }
        }
        (*p)++;
    }
    return -1;
}

static int read_string_token(const char **p, char *out, size_t out_size)
{
    if (**p != '"') return -1;
    (*p)++;
    size_t d = 0;
    while (**p != '\0') {
        unsigned char c = (unsigned char)**p;
        if (c == '"') {
            (*p)++;
            if (out && out_size > 0) out[d < out_size ? d : out_size - 1] = '\0';
            return 0;
        }
        if (c < 0x20) return -1;
        if (c == '\\') {
            (*p)++;
            char esc = **p;
            if (esc == '\0') return -1;
            if (esc == 'u') {
                for (int i = 0; i < 4; i++) {
                    (*p)++;
                    unsigned char h = (unsigned char)**p;
                    if (!((h >= '0' && h <= '9') || (h >= 'a' && h <= 'f') || (h >= 'A' && h <= 'F'))) return -1;
                }
                if (out && d + 1 < out_size) out[d++] = '?';
            } else {
                if (strchr("\"\\/bfnrt", esc) == NULL) return -1;
                if (out && d + 1 < out_size) out[d++] = esc;
            }
        } else {
            if (out && d + 1 < out_size) out[d++] = (char)c;
        }
        (*p)++;
    }
    return -1;
}

static int skip_value(const char **p, int depth);

static int skip_array(const char **p, int depth)
{
    if (depth > 32) return -1;
    if (**p != '[') return -1;
    (*p)++;
    skip_ws(p);
    if (**p == ']') { (*p)++; return 0; }
    for (;;) {
        skip_ws(p);
        if (skip_value(p, depth + 1) < 0) return -1;
        skip_ws(p);
        if (**p == ',') { (*p)++; continue; }
        if (**p == ']') { (*p)++; return 0; }
        return -1;
    }
}

static int skip_object(const char **p, int depth)
{
    if (depth > 32) return -1;
    if (**p != '{') return -1;
    (*p)++;
    skip_ws(p);
    if (**p == '}') { (*p)++; return 0; }
    for (;;) {
        skip_ws(p);
        if (skip_string(p) < 0) return -1;
        skip_ws(p);
        if (**p != ':') return -1;
        (*p)++;
        skip_ws(p);
        if (skip_value(p, depth + 1) < 0) return -1;
        skip_ws(p);
        if (**p == ',') { (*p)++; continue; }
        if (**p == '}') { (*p)++; return 0; }
        return -1;
    }
}

static int skip_value(const char **p, int depth)
{
    skip_ws(p);
    const char *s = *p;
    if (*s == '"') return skip_string(p);
    if (*s == '{') return skip_object(p, depth);
    if (*s == '[') return skip_array(p, depth);
    if (strncmp(s, "true", 4) == 0) { *p = s + 4; return 0; }
    if (strncmp(s, "false", 5) == 0) { *p = s + 5; return 0; }
    if (strncmp(s, "null", 4) == 0) { *p = s + 4; return 0; }
    if (*s == '-' || (*s >= '0' && *s <= '9')) {
        if (*s == '-') s++;
        if (*s < '0' || *s > '9') return -1;
        while (*s >= '0' && *s <= '9') s++;
        if (*s == '.') {
            s++;
            if (*s < '0' || *s > '9') return -1;
            while (*s >= '0' && *s <= '9') s++;
        }
        if (*s == 'e' || *s == 'E') {
            s++;
            if (*s == '+' || *s == '-') s++;
            if (*s < '0' || *s > '9') return -1;
            while (*s >= '0' && *s <= '9') s++;
        }
        *p = s;
        return 0;
    }
    return -1;
}

/* Returns 1 for top-level "status":"SUCCESS", 2 for NO_GRANT, 0 otherwise/rejected. */
static int parse_auth_status(const char *json, size_t len)
{
    if (!json || len == 0) return 0;
    char *buf = malloc(len + 1);
    if (!buf) return 0;
    memcpy(buf, json, len);
    buf[len] = '\0';
    /* Embedded NUL bytes are invalid JSON */
    if (strlen(buf) != len) {
        secure_clean(buf, len + 1);
        free(buf);
        return 0;
    }

    const char *p = buf;
    int result = 0;
    int saw_status = 0;
    int valid = 0;
    skip_ws(&p);
    if (*p == '{') {
        p++;
        skip_ws(&p);
        if (*p == '}') {
            p++;
            skip_ws(&p);
            valid = (*p == '\0');
        } else {
            valid = 1;
            for (;;) {
                skip_ws(&p);
                char key[64];
                if (read_string_token(&p, key, sizeof(key)) < 0) { valid = 0; break; }
                skip_ws(&p);
                if (*p != ':') { valid = 0; break; }
                p++;
                skip_ws(&p);
                if (strcmp(key, "status") == 0) {
                    if (saw_status) { valid = 0; break; }
                    saw_status = 1;
                    char val[64];
                    if (read_string_token(&p, val, sizeof(val)) < 0) { valid = 0; break; }
                    if (strcmp(val, "SUCCESS") == 0) result = 1;
                    else if (strcmp(val, "NO_GRANT") == 0) result = 2;
                    else result = 0;
                } else {
                    if (skip_value(&p, 1) < 0) { valid = 0; break; }
                }
                skip_ws(&p);
                if (*p == ',') { p++; continue; }
                if (*p == '}') {
                    p++;
                    skip_ws(&p);
                    valid = (*p == '\0');
                    break;
                }
                valid = 0;
                break;
            }
        }
    }

    secure_clean(buf, len + 1);
    free(buf);
    if (!valid || !saw_status) return 0;
    return result;
}

PAM_EXTERN int pam_sm_authenticate(pam_handle_t *pamh, int flags, int argc, const char **argv)
{
    (void)flags;
    const char *socket_path = DEFAULT_SOCKET_PATH;
    int timeout_sec = DEFAULT_TIMEOUT_SEC;
    int debug = 0;

    for (int i = 0; i < argc; i++) {
        if (strncmp(argv[i], "socket=", 7) == 0) {
            socket_path = argv[i] + 7;
        } else if (strncmp(argv[i], "timeout=", 8) == 0) {
            char *end = NULL;
            long parsed = strtol(argv[i] + 8, &end, 10);
            if (end != argv[i] + 8 && *end == '\0' && parsed > 0) {
                if (parsed > MAX_TIMEOUT_SEC) parsed = MAX_TIMEOUT_SEC;
                timeout_sec = (int)parsed;
            } else {
                timeout_sec = DEFAULT_TIMEOUT_SEC;
            }
        } else if (strcmp(argv[i], "debug") == 0) {
            debug = 1;
        }
    }

    const char *username = NULL;
    int rc = pam_get_user(pamh, &username, NULL);
    if (rc == PAM_CONV_AGAIN || rc == PAM_INCOMPLETE) {
        return rc;
    }
    if (rc != PAM_SUCCESS || username == NULL || username[0] == '\0') {
        if (debug) syslog(LOG_AUTHPRIV | LOG_DEBUG, "pam_tether: pam_get_user failed or empty username");
        return PAM_USER_UNKNOWN;
    }

    const void *service_item = NULL;
    if (pam_get_item(pamh, PAM_SERVICE, &service_item) != PAM_SUCCESS) {
        if (debug) syslog(LOG_AUTHPRIV | LOG_ERR, "pam_tether: pam_get_item(PAM_SERVICE) failed");
        return PAM_SERVICE_ERR;
    }
    const char *service = (const char *)service_item;
    if (service == NULL) service = "unknown";

    if (debug) {
        syslog(LOG_AUTHPRIV | LOG_DEBUG, "pam_tether: authenticating user for service");
    }

    long long deadline_ms = monotonic_ms() + (long long)timeout_sec * 1000LL;

    int fd = socket(AF_UNIX, SOCK_STREAM | SOCK_CLOEXEC, 0);
    if (fd < 0) {
        if (debug) syslog(LOG_AUTHPRIV | LOG_WARNING, "pam_tether: socket() failed: %m");
        return PAM_AUTHINFO_UNAVAIL;
    }

    int sock_flags = fcntl(fd, F_GETFL, 0);
    if (sock_flags < 0 || fcntl(fd, F_SETFL, sock_flags | O_NONBLOCK) < 0) {
        if (debug) syslog(LOG_AUTHPRIV | LOG_WARNING, "pam_tether: fcntl failed: %m");
        close(fd);
        return PAM_AUTHINFO_UNAVAIL;
    }

    struct sockaddr_un addr;
    memset(&addr, 0, sizeof(addr));
    addr.sun_family = AF_UNIX;

    if (strlen(socket_path) >= sizeof(addr.sun_path)) {
        if (debug) syslog(LOG_AUTHPRIV | LOG_ERR, "pam_tether: socket path length exceeds buffer");
        close(fd);
        return PAM_SERVICE_ERR;
    }
    strncpy(addr.sun_path, socket_path, sizeof(addr.sun_path) - 1);
    addr.sun_path[sizeof(addr.sun_path) - 1] = '\0';

    int cr = connect(fd, (struct sockaddr *)&addr, sizeof(addr));
    if (cr < 0 && errno != EINPROGRESS) {
        if (debug) syslog(LOG_AUTHPRIV | LOG_DEBUG, "pam_tether: connect failed: %m");
        close(fd);
        return PAM_AUTHINFO_UNAVAIL;
    }
    if (cr < 0) {
        if (wait_fd(fd, POLLOUT, deadline_ms) < 0) {
            close(fd);
            return PAM_AUTHINFO_UNAVAIL;
        }
        int so_error = 0;
        socklen_t err_len = sizeof(so_error);
        if (getsockopt(fd, SOL_SOCKET, SO_ERROR, &so_error, &err_len) != 0 || so_error != 0) {
            close(fd);
            return PAM_AUTHINFO_UNAVAIL;
        }
    }

    // Verify peer identity via SO_PEERCRED: the daemon must run as root.
    struct ucred cred;
    socklen_t cred_len = sizeof(cred);
    memset(&cred, 0, sizeof(cred));
    if (getsockopt(fd, SOL_SOCKET, SO_PEERCRED, &cred, &cred_len) != 0 || cred_len != sizeof(cred)) {
        if (debug) syslog(LOG_AUTHPRIV | LOG_ERR, "pam_tether: failed to retrieve SO_PEERCRED: %m");
        close(fd);
        return PAM_AUTHINFO_UNAVAIL;
    }

    uid_t required_uid = 0;
#ifdef TETHER_PAM_TESTING
    /* Test-only build may talk to a mock daemon running as the test user. */
    required_uid = geteuid();
#endif
    if (cred.uid != required_uid) {
        if (debug) syslog(LOG_AUTHPRIV | LOG_ERR, "pam_tether: peer UID %u unauthorized (expected %u)", cred.uid, required_uid);
        close(fd);
        return PAM_AUTHINFO_UNAVAIL;
    }

    char esc_user[256];
    char esc_svc[256];
    if (json_escape_string(username, esc_user, sizeof(esc_user)) < 0) {
        close(fd);
        return PAM_SERVICE_ERR;
    }
    if (json_escape_string(service, esc_svc, sizeof(esc_svc)) < 0) {
        secure_clean(esc_user, sizeof(esc_user));
        close(fd);
        return PAM_SERVICE_ERR;
    }

    char req_json[1024];
    int json_len = snprintf(req_json, sizeof(req_json),
        "{\"action\":\"AUTH_REQUEST\",\"user\":\"%s\",\"service\":\"%s\"}",
        esc_user, esc_svc);

    secure_clean(esc_user, sizeof(esc_user));
    secure_clean(esc_svc, sizeof(esc_svc));

    if (json_len <= 0 || (size_t)json_len >= sizeof(req_json)) {
        close(fd);
        return PAM_SERVICE_ERR;
    }

    uint32_t len_be = htonl((uint32_t)json_len);
    if (write_all(fd, &len_be, 4, deadline_ms) < 0 ||
        write_all(fd, req_json, (size_t)json_len, deadline_ms) < 0) {
        if (debug) syslog(LOG_AUTHPRIV | LOG_WARNING, "pam_tether: write to socket failed: %m");
        secure_clean(req_json, sizeof(req_json));
        close(fd);
        return PAM_AUTHINFO_UNAVAIL;
    }
    secure_clean(req_json, sizeof(req_json));

    uint32_t resp_len_be = 0;
    if (read_all(fd, &resp_len_be, 4, deadline_ms) < 0) {
        if (debug) syslog(LOG_AUTHPRIV | LOG_DEBUG, "pam_tether: failed reading response length: %m");
        close(fd);
        return PAM_AUTHINFO_UNAVAIL;
    }

    uint32_t resp_len = ntohl(resp_len_be);
    if (resp_len == 0 || resp_len > MAX_BUFFER_SIZE) {
        if (debug) syslog(LOG_AUTHPRIV | LOG_WARNING, "pam_tether: invalid response length %u", resp_len);
        close(fd);
        return PAM_SERVICE_ERR;
    }

    char *resp_buf = malloc((size_t)resp_len + 1);
    if (resp_buf == NULL) {
        close(fd);
        return PAM_BUF_ERR;
    }

    if (read_all(fd, resp_buf, resp_len, deadline_ms) < 0) {
        secure_clean(resp_buf, (size_t)resp_len + 1);
        free(resp_buf);
        close(fd);
        return PAM_AUTHINFO_UNAVAIL;
    }
    close(fd);
    resp_buf[resp_len] = '\0';

    int status_code = parse_auth_status(resp_buf, resp_len);
    int auth_result = PAM_AUTH_ERR;
    if (status_code == 1) {
        auth_result = PAM_SUCCESS;
    } else if (status_code == 2) {
        auth_result = PAM_AUTHINFO_UNAVAIL;
    } else {
        auth_result = PAM_AUTH_ERR;
    }

    secure_clean(resp_buf, (size_t)resp_len + 1);
    free(resp_buf);
    return auth_result;
}

PAM_EXTERN int pam_sm_setcred(pam_handle_t *pamh, int flags, int argc, const char **argv)
{
    (void)pamh;
    (void)flags;
    (void)argc;
    (void)argv;
    return PAM_SUCCESS;
}

PAM_EXTERN int pam_sm_acct_mgmt(pam_handle_t *pamh, int flags, int argc, const char **argv)
{
    (void)pamh;
    (void)flags;
    (void)argc;
    (void)argv;
    return PAM_IGNORE;
}

PAM_EXTERN int pam_sm_open_session(pam_handle_t *pamh, int flags, int argc, const char **argv)
{
    (void)pamh;
    (void)flags;
    (void)argc;
    (void)argv;
    return PAM_IGNORE;
}

PAM_EXTERN int pam_sm_close_session(pam_handle_t *pamh, int flags, int argc, const char **argv)
{
    (void)pamh;
    (void)flags;
    (void)argc;
    (void)argv;
    return PAM_IGNORE;
}

PAM_EXTERN int pam_sm_chauthtok(pam_handle_t *pamh, int flags, int argc, const char **argv)
{
    (void)pamh;
    (void)flags;
    (void)argc;
    (void)argv;
    return PAM_SERVICE_ERR;
}
