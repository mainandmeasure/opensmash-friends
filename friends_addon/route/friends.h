/* SPDX-License-Identifier: GPL-3.0-or-later */
#pragma once
#include <stdint.h>
typedef struct Ctx { uint64_t x[31], sp; } Ctx;   /* (the beginning of it: hook.h) */
typedef void (*HookFn)(Ctx *c, void *user);
typedef void (*HookOrig)(Ctx *c);
typedef struct HookApi {
    uint32_t size, version;
    int (*install)(uint64_t address, HookFn replacement, void *user, HookOrig *orig);
    int (*install_name)(const char *name, HookFn replacement, void *user, HookOrig *orig);
    int (*remove)(int id);
    int (*enable)(int id);
    long long (*calls)(int id);
    uint64_t (*address)(const char *name);
    void (*call)(Ctx *c, uint64_t address);
    void (*log)(const char *text);
    const char *(*error)(void);
} HookApi;
void friends_start(const HookApi *a);   /* friends.c: the game's own friends list and Friends' Arenas */
