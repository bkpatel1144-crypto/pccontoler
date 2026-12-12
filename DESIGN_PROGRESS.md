# Design progress (version 1.2.0)

Applied DESIGN_TEMPLATE.md to both apps. See DESIGN.md for the rules and decisions.

## Done
- Shared design system: colours (light, dark, high contrast), type, spacing, radii, glass, springs, reduced motion. Windows' own settings are followed automatically.
- Admin app: main window, card per PC, live viewer, file browser, send progress, reports, day detail with chart, screenshot history, rules, every message and question box.
- Employee side: one-window setup (install, change password, repair, remove), viewing / controlling notices, lock screen, admin messages, "ask for help", "what can my administrator see?".
- Performance: agent at below-normal priority; screen buffers reused and released after 2 idle minutes; unchanged screens are not re-encoded; admin requests pictures only while its window is visible.

## Checked (screenshots)
- Admin: light, dark, high contrast, reduced motion (11 screens each).
- Employee: light and dark (10 screens each).
- End-to-end test: 29 of 29 checks passed.

## Not checked
- A real install as a Windows service (needs the owner's go-ahead and a Windows permission click).
- Opaque mode (transparency effects off) and 200% scaling were not captured.
- Several real PCs on the office Wi-Fi at once.
