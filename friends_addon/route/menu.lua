-- SPDX-License-Identifier: GPL-3.0-or-later
-- The friends in Smash's own menus (menu.c runs this before each of the game's menu scripts).
-- "Shared Content" in the Online menu is FRIENDS. Its pages are the game's Options screen: six tiles, their words, pictures and
-- the line below come from the companion, and what is chosen goes back to it. The tiles, sounds and animations are the game's.
if osf or not UiScriptPlayer then return end
osf = {}
local ask = UiScriptPlayer.require2
function osf.do_(what, a, b) return ask("osf", what, a or "", b or "") end
function osf.log(t) ask("osf", "log", tostring(t)) end
function osf.get(k) return ask("osf", "get", k) end
function osf.set(k, v) ask("osf", "set", k, tostring(v)) end
function osf.label(t) return ask("osf", "label", t) end
function osf.event(...) ask("osf", "event", table.concat({...}, "\31")) end

osf.tick = function() end
if osf.get("dev") ~= "" then   -- (a build for tests only)
  osf.tick = function()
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

local function open_page(which)
  osf.set("page", which)
  root_type = SEQUENCE_OPTION_ONLINE
  state:set(STATE_TERM)
end

osf.patch["menu/main/main_menu_footer"] = function(m)
  local update = m.update
  m.update = function(self, ...)
    osf.tick()
    if osf.online and osf.get("arena") == "1" then osf.set("arena", "") osf.set("go", "SEQUENCE_ONLINE_MELEE_ROOM") end
    if osf.online and osf.get("go") ~= "" and state and STATE_TERM then
      local to = _G[osf.get("go")]
      osf.set("go", "")
      if to then root_type = to state:set(STATE_TERM) end
    end
    return update(self, ...)
  end
end

-- ---- into the arena by itself: the host's is created, a friend's is joined
-- Which screen it is on comes from the game's own layouts (the one that takes the buttons), read again before every press. One
-- button at a time; whatever is not expected here ends it, and the screen is the player's.

local PANELS = {"online_room_subwindow", "online_room_detail", "online_room_search_list", "online_room_search", "online_room_make", "online_room_top"}
local w = {panel = "", since = 0, pressed = 0, count = 0}

local function finish(why) osf.set("walk", "") osf.log("the way into the arena: " .. why) end

function osf.walk()
  local way = osf.get("walk")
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
    if LayoutRootList and LayoutRootList.online_room_top then
      osf.tick()
      local ok, e = pcall(osf.walk)
      if not ok then finish(tostring(e)) end
    end
    return update(...)
  end
end

osf.patch["menu/main/main_menu_layer_online"] = function(m)
  local initialize = m.initialize
  m.initialize = function(self, ...)
    osf.set("page", "")
    osf.do_("scene", "1")
    if osf.get("dev") ~= "" then osf.log("in online") end
    local r = initialize(self, ...)
    osf.online = self
    local function to(id, which, help, name)
      local b = self.button_table and self.button_table[id]
      if not b then return end
      b.sequence, b.state = nil, nil
      b.func_decide = function() open_page(which) end
      if self.footer_table and self.footer_table[id] then self.footer_table[id].label = osf.label(help) end
      if self.howto_table then self.howto_table[id] = nil end
      if name then
        local tile = self.layout_view:get_parts(self.selector_parts):get_pane(b.parts)
        for _, p in ipairs({"txt_on", "txt_off"}) do
          local t = tile and self.layout_view:get_parts(self.selector_parts):get_parts(b.parts):get_pane(p)
          if t and t:is_valid() then t:set_text_string(name) end
        end
      end
    end
    to(button.ONLINE_SHARE, "friends", "See who is online and invite them to play.", "Friends")
    return r
  end
end

-- ---- a page of ours, on the first screen of the Options

local SLOT = {"set_btn_00", "set_btn_03", "set_btn_01", "set_btn_04", "set_btn_02", "set_btn_05"}   -- (left to right, row by row)

local function split(s, by)
  local t = {}
  for w in (s .. by):gmatch("(.-)" .. by) do t[#t + 1] = w end
  return t
end

local function page_main()
  local ID = {BUTTON_ID_MELEE, BUTTON_ID_BUTTON, BUTTON_ID_SOUND, BUTTON_ID_VIDEO, BUTTON_ID_ONLINE, BUTTON_ID_LANGUAGE}
  local common = require_("common/ui_common")
  local view = layout_root:get_root_view()
  layout_view = view
  layout_root:set_enable_input(false)
  coroutine.yield()
  local selector, config = LayoutButtonSelector:new(), LayoutButtonSelectorConfig:new()
  selector:setup(view, "selector", config)
  for i, s in ipairs(SLOT) do selector:setup_button(ID[i], s) end
  selector:set_focus(true)

  local turn, rows, first, waits = "", {}, 0, {}
  local depth, message, last = 1, "", ""

  local function slot_of(id) for i = 1, 6 do if ID[i] == id then return i end end end
  local function row_of(id) local s = slot_of(id) return s and rows[first + s] end

  local function help(row)
    local h = message ~= "" and message or row and row.help or ""
    local pages = (#rows + 5) // 6
    if pages > 1 then h = h .. (h ~= "" and "     " or "") .. "L/R: page " .. (first // 6 + 1) .. " of " .. pages end
    if h ~= last then last = h ComFrameActor.set_footer_message(h ~= "" and osf.label(h) or "") end
  end

  -- The game's own buttons have letters of one size, never squeezed. So has a page. What is too long is cut with an ellipsis; the
  -- whole of it is on the friend's own page. ROOM: letters of full size beside each other.
  local ROOM, MOST, LEAST = 10, 0.8, 0.58
  local function wide(t)   -- (capitals are wider)
    local big = select(2, t:gsub("[%u%dmw@]", ""))
    return (utf8.len(t) or #t) + big * 0.35
  end
  local function fit(t, size)
    local n = utf8.len(t)
    if not n or wide(t) <= ROOM / size then return t end
    while n > 1 and wide(t:sub(1, utf8.offset(t, n + 1) - 1)) + 1 > ROOM / size do n = n - 1 end
    return (t:sub(1, utf8.offset(t, n + 1) - 1):gsub("%s+$", "")) .. "\u{2026}"
  end
  local function line_of(row) return (wide(row.line) > ROOM / LEAST and row.line:gsub("^Playing ", "") or row.line) end

  local function draw()
    waits = {}
    local size = MOST
    for i = 1, 6 do
      local row = rows[first + i]
      if row then size = math.min(size, math.max(LEAST, ROOM / math.max(wide(row.name), wide(line_of(row)), 1))) end
    end
    for i, s in ipairs(SLOT) do
      local row, tile = rows[first + i], view:get_parts(s)
      view:get_pane(s):set_visible(row ~= nil)
      selector:set_selectable(ID[i], row ~= nil)
      if row then
        local text, icon = tile:get_pane("set_txt_off_melee"), tile:get_pane("icon_off_melee")
        local line = line_of(row)
        osf.do_("font", tostring(size), text)
        text:set_text_string(line ~= "" and fit(row.name, size) .. "\n" .. fit(line, size) or fit(row.name, size))
        if row.picture ~= "" then waits[#waits + 1] = {icon, row.picture} icon:set_visible(true)
        else icon:set_visible(false) end
      end
    end
  end

  local function pictures()
    for i, s in ipairs(SLOT) do
      local row = rows[first + i]
      if row and row.picture ~= "" then osf.do_("tint", "", view:get_parts(s):get_pane("icon_off_melee")) end
    end
    for i = #waits, 1, -1 do
      local r = osf.do_("picture", waits[i][2], waits[i][1])
      if r ~= "wait" then
        if r == "none" then waits[i][1]:restore_texture() end
        table.remove(waits, i)
      end
    end
  end

  local function read()
    local t = osf.do_("page", turn)
    if t == "" then return false end
    local lines = split(t, "\n")
    turn = lines[1]
    local before = selector:get_selected_button_id()
    local was = row_of(before)
    local want = was and was.key or ""
    rows = {}
    for i = 2, #lines do
      local f = split(lines[i], "\31")
      if f[1] == "P" then
        depth, message = tonumber(f[2]) or 1, f[5] or ""
        ComFrameActor.set_titles(osf.label(f[3]), f[4] ~= "" and osf.label(f[4]) or "")
        if f[6] and f[6] ~= "" then want = f[6] end
        if f[2] == "0" then depth = 0 end
      elseif f[1] == "R" then
        rows[#rows + 1] = {key = f[2], name = f[3], line = f[4], help = f[5], picture = f[6], icon = f[7] or "", types = f[8] or "", typed = f[9] or "", write = f[10] or ""}
      end
    end
    local at = 1
    for i, r in ipairs(rows) do if r.key == want then at = i end end
    first = (at - 1) // 6 * 6
    draw()
    selector:select_button(ID[at - first], true)
    last = ""
    help(rows[at])
    return true
  end

  local function turn_page(by)
    local pages = (#rows + 5) // 6
    if pages < 2 then return end
    first = (first // 6 + by) % pages * 6
    draw()
    selector:select_button(ID[1], true)
    UiSoundManager:play_se_label("se_system_page_change")
  end

  local input = layout_root:get_virtual_input()
  local PREV, NEXT, KEY_X, KEY_Y = VI_BUTTON_EXTRA20, VI_BUTTON_EXTRA21, VI_BUTTON_EXTRA22, VI_BUTTON_EXTRA23
  input:set_assign(PREV, LIB_BUTTON_L, false)
  input:set_assign(NEXT, LIB_BUTTON_R, false)
  input:set_assign(KEY_X, LIB_BUTTON_X, false)
  input:set_assign(KEY_Y, LIB_BUTTON_Y, false)
  local function write(row, title, before)
    coroutine.yield()
    local text = osf.do_("type", title, before)
    if text ~= "" then osf.event("typed", row.key, text) end
  end

  osf.event("open", osf.get("page"))
  for _ = 1, 90 do if read() then break end coroutine.yield() end
  if turn == "" then
    rows = {{key = "", name = "FRIENDS", line = "is not running", help = "Start OpenSmash with its launcher: the friends come with it.", picture = "", icon = "", types = "", typed = "", write = ""}}
    draw()
  end
  pictures()
  common.fade_in(false)
  view:play_animation("in", 1.0)
  layout_root:set_enable_input(true)

  osf.view = view
  local shown
  while true do
    osf.tick()
    read()
    if depth == 0 then break end
    pictures()
    if selector:is_cancelled() then ComFrameActor.press_cancel() end
    if ComFrameActor.is_cancelled() or selector:is_cancelled() then
      UiSoundManager:play_se_label("se_system_cancel")
      if depth <= 1 or turn == "" then break end
      osf.event("back")
    end
    local id = selector:get_selected_button_id()
    if id ~= shown then shown = id message = "" end
    help(row_of(id))
    local decided = selector:get_decided_button_id()
    if decided ~= BUTTON_ID_NONE then
      local row = row_of(decided)
      if row and row.key:find("^go:SEQUENCE_") then osf.set("go", (row.key:sub(4):gsub(":.*", ""))) break end   -- (one of the game's own menus)
      if row and row.key ~= "" then
        if row.types ~= "" then write(row, row.types, row.typed) else osf.event("choose", row.key) end
      end
    end
    local at = row_of(id)
    if at and at.key ~= "" then
      if input:is_pressed(KEY_X) then if at.write ~= "" then write(at, at.write, "") else osf.event("key", "X", at.key) end
      elseif input:is_pressed(KEY_Y) then osf.event("key", "Y", at.key) end
    end
    if input:is_pressed(NEXT) then turn_page(1) elseif input:is_pressed(PREV) then turn_page(-1) end
    coroutine.yield()
  end
  osf.event("close")
  osf.set("page", "")
  layout_root:set_enable_input(false)
  common.fade_out(true)
  return SCENE_EXIT_CODE_CANCEL
end

-- after a scene's script: the first screen of the Options is ours while a page of ours is asked for
-- (which scene it is shows only when its main starts: the game sets the numbers of its buttons after the script)
local wrapped
function osf.after()
  if not main or main == wrapped then return end
  local theirs = main
  wrapped = function(...)
    if BUTTON_ID_LANGUAGE and BUTTON_ID_MELEE and osf.get("page") ~= "" then
      osf.do_("scene", "2")
      local ok, r = pcall(page_main)
      if ok then return r end
      osf.log("page: " .. tostring(r))
      osf.set("page", "")
    end
    return theirs(...)
  end
  main = wrapped
end
