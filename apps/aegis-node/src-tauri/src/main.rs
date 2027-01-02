// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

// Prevents additional console window on Windows in release, DO NOT REMOVE!!
#![cfg_attr(not(debug_assertions), windows_subsystem = "windows")]

fn main() {
    aegis_node_lib::run()
}
