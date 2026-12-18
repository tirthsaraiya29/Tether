CC ?= gcc
override CFLAGS += -O2 -Wall -Wextra -Werror -fPIC -fstack-protector-strong -fstack-clash-protection -D_FORTIFY_SOURCE=2 -Wformat-security
LDFLAGS ?=
HARDEN_LDFLAGS = -Wl,-z,relro,-z,now,-z,noexecstack,-z,defs

TARGET = pam_tether.so
TEST_TARGET = test_pam_tether

all: $(TARGET) $(TEST_TARGET)

$(TARGET): pam_tether.c
	$(CC) $(CFLAGS) -shared $(HARDEN_LDFLAGS) -o $@ pam_tether.c -lpam $(LDFLAGS)

$(TEST_TARGET): test_pam_tether.c pam_tether.c
	$(CC) $(CFLAGS) -DTETHER_PAM_TESTING -o $@ test_pam_tether.c pam_tether.c -lpam $(LDFLAGS)

test: $(TEST_TARGET)
	./$(TEST_TARGET)

clean:
	rm -f $(TARGET) $(TEST_TARGET) *.o

.PHONY: all test clean
