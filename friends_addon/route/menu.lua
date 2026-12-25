-- SPDX-License-Identifier: GPL-3.0-or-later
-- The friends in Smash's own menus (menu.c runs this before each of the game's menu scripts).
-- The friends' drop-down is the companion's (companion\DropMenu.cs, drop.c, hud.c). What only the game can do for it is done here:
-- its own sounds and its own keyboard. And the way into an arena is walked here, button by button.
if osf or not UiScriptPlayer then return end
osf = {}
local ask = UiScriptPlayer.require2
function osf.do_(what, a, b) return ask("osf", what, a or "", b or "") end
function osf.log(t) ask("osf", "log", tostring(t)) end
function osf.get(k) return ask("osf", "get", k) end
function osf.set(k, v) ask("osf", "set", k, tostring(v)) end
function osf.label(t) return ask("osf", "label", t) end
function osf.event(...) ask("osf", "event", table.concat({...}, "\31")) end

local dev = osf.get("dev") ~= ""   -- (a build for tests only)
function osf.tick()
  local sound = osf.do_("sound")
  if sound ~= "" and UiSoundManager then UiSoundManager:play_se_label(sound) end
  local wants = osf.do_("wants")
  local title, before = wants:match("^([^\31]+)\31(.*)$")
  local way = wants:match("^walk:(%l+)$")
  if way then   -- (into an arena from the game's menus: as when the game starts with it)
    osf.do_("walkon")
    osf.set("walk", way) osf.set("walked", "")
    if osf.online then osf.set("arena", "1") end
  end
  if title then
    osf.event("typing")
    osf.event("typed", osf.do_("type", title, before))
  end
  if dev then
    local c = ask("osf", "cmd", "")
    if c ~= "" then
      local f, e = load(c, "cmd")
      local ok, x = pcall(f or function() error(e, 0) end)
      osf.log("cmd " .. tostring(ok) .. " " .. tostring(x))
    end
  end
end

-- ---- the main menu

osf.patch = {}
local require_ = UiScriptPlayer.require
local patched = {}
UiScriptPlayer.require = function(name)
  local m = require_(name)
  local p = osf.patch[name]
  if p and not patched[name] then
    patched[name] = true
    local ok, e = pcall(p, m)
    if not ok then osf.log(name .. ": " .. tostring(e)) end
  end
  return m
end

osf.patch["menu/main/main_menu_footer"] = function(m)
  local update = m.update
  m.update = function(self, layer, ...)
    osf.tick()
    if layer and layer == osf.first then osf.do_("top") end
    if osf.online and osf.get("arena") == "1" then osf.set("arena", "") osf.set("go", "SEQUENCE_ONLINE_MELEE_ROOM") end
    if osf.online and osf.get("go") ~= "" and state and STATE_TERM then
      local to = _G[osf.get("go")]
      osf.set("go", "")
      if to then root_type = to state:set(STATE_TERM) end
    end
    return update(self, layer, ...)
  end
end

osf.patch["menu/main/main_menu_layer_top"] = function(m) osf.first = m end

-- ---- into the arena by itself: the host's is created, a friend's is joined
-- Which screen it is on comes from the game's own layouts (the one that takes the buttons), read again before every press. One
-- button at a time; whatever is not expected here ends it, and the screen is the player's.

local PANELS = {"online_room_subwindow", "online_room_detail", "online_room_search_list", "online_room_search", "online_room_make", "online_room_top"}
local w = {panel = "", since = 0, pressed = 0, count = 0}

local function finish(why) osf.set("walk", "") osf.log("the way into the arena: " .. why) end

function osf.walk()
  local way = osf.get("walk")
  if way ~= w.way then w = {panel = "", since = 0, pressed = 0, count = 0, way = way} end
  if way == "" or not LayoutRootList or not LayoutRootList.online_room_top then return end
  local now, ended, open, shown, answers = osf.do_("walk"):match("(%d+) (%d+) (%d+) (%d+) (%d+)")
  now, open, shown, answers = tonumber(now), tonumber(open), tonumber(shown), tonumber(answers)
  if ended ~= "0" then return finish("the player goes on") end
  local panel = ""
  for _, n in ipairs(PANELS) do
    local r = LayoutRootList[n]
    if r and r:is_enable_input() then panel = n:sub(13) break end
  end
  if panel ~= w.panel then w.panel, w.since, w.step, w.took = panel, now, 0, nil osf.log("arena screen: " .. panel) end
  if not w.began then   -- (once in a game: who comes back from an arena wants to choose)
    if osf.get("walked") ~= "" then return finish("it was walked already") end
    osf.set("walked", "1")
    w.began = now
  end
  local waits = way == "join" and panel == "top" and open == 0
  if waits then   -- (the friend's arena is not there yet; the player may do something else)
    if now - w.began > 300000 then finish("no friend's arena in five minutes") end
    w.waited = true
    return
  end
  if w.waited then w.waited = nil w.began = now end
  if now - w.began > 90000 then return finish("it took too long") end
  if panel == "" then return end   -- (between two screens, or a message of the game's: the player answers it)
  osf.do_("walk", "-")   -- (the player's buttons wait, B ends it)
  if now - w.since < 500 or now - w.pressed < 500 then return end
  local function press(b)
    w.count, w.pressed, w.step = w.count + 1, now, w.step + 1
    if w.count > 30 then return finish("too many presses") end
    osf.do_("walk", b)
  end
  if panel == "detail" then press(w.step % 2 == 0 and "RIGHT" or "A")   -- (Cancel is chosen first)
  elseif way == "host" then
    if panel == "top" then press("A")
    elseif panel == "make" then press("PLUS")
    else finish("another screen: " .. panel) end
  elseif panel == "top" then press(w.step == 0 and "DOWN" or "A")
  elseif panel == "make" then press("B")   -- (the first press down was not taken)
  elseif panel == "search" then w.answers = answers press("A")
  elseif panel == "search_list" then
    if answers == w.answers then return end
    if shown == 1 and not w.took then if now - w.since > 1000 and now - w.pressed > 1000 then w.took = true press("A") end
    elseif shown == 1 then   -- (an arena that opened this moment is in the answer, but not on the screen yet: once more)
      if now - w.pressed > 2500 then w.took = nil w.answers = answers press("X") end
    elseif shown > 1 then finish("the player picks one of " .. shown)
    elseif now - w.pressed > 4000 then w.answers = answers press("X") end
  else finish("another screen: " .. panel) end
end

osf.patch["common/state_function"] = function(m)
  local update = m.update
  if not update then return end
  m.update = function(...)
    if not osf.online then osf.tick() end   -- (the main menu says it itself)
    if LayoutRootList and LayoutRootList.online_room_top then
      local ok, e = pcall(osf.walk)
      if not ok then finish(tostring(e)) end
    end
    return update(...)
  end
end

osf.patch["menu/main/main_menu_layer_online"] = function(m)
  local initialize = m.initialize
  m.initialize = function(self, ...)
    if dev then osf.log("in online") end
    local r = initialize(self, ...)
    osf.online = self
    return r
  end
end
