// Shared interactive workspace controller for Super Admin, Operations Admin, and Support Admin
(function () {
    "use strict";

    function initAdminWorkspace() {
        const ws = document.querySelector(".admin-workspace[data-ws-key]");
        if (!ws) return;

        const wsKey = ws.getAttribute("data-ws-key") || "admin";
        const defaultPanel = ws.getAttribute("data-default-panel") || "";
        const forcedPanel = ws.getAttribute("data-force-panel") || "";
        const storageKey = "admin_active_panel_" + wsKey;

        const sidebar = ws.querySelector(".admin-sidebar");
        const mobileBtn = ws.querySelector(".admin-mobile-toggle");
        const navLinks = ws.querySelectorAll(".admin-nav-link[data-panel]");
        const panels = ws.querySelectorAll(".admin-panel[data-panel]");
        const kpiCards = ws.querySelectorAll(".admin-kpi-card[data-panel]");
        const groupBtns = ws.querySelectorAll(".admin-nav-group-btn");

        function setGroupOpen(group, open) {
            if (!group) return;
            group.classList.toggle("open", open);
            const btn = group.querySelector(".admin-nav-group-btn");
            if (btn) btn.setAttribute("aria-expanded", open ? "true" : "false");
        }

        function activatePanel(panelId, scrollIntoView) {
            if (!panelId) return;

            if (panelId === "__all__") {
                panels.forEach(p => p.classList.add("active"));
                navLinks.forEach(l => l.classList.toggle("active", l.getAttribute("data-panel") === "__all__"));
                kpiCards.forEach(k => k.classList.remove("active"));
                try { sessionStorage.setItem(storageKey, "__all__"); } catch (_) { }
                return;
            }

            let found = false;
            panels.forEach(p => {
                const match = p.getAttribute("data-panel") === panelId;
                p.classList.toggle("active", match);
                if (match) found = true;
            });

            if (!found) {
                if (defaultPanel && defaultPanel !== panelId) {
                    activatePanel(defaultPanel, false);
                }
                return;
            }

            navLinks.forEach(link => {
                const match = link.getAttribute("data-panel") === panelId;
                link.classList.toggle("active", match);
                if (match) {
                    const group = link.closest(".admin-nav-group");
                    if (group) setGroupOpen(group, true);
                }
            });

            kpiCards.forEach(card => {
                card.classList.toggle("active", card.getAttribute("data-panel") === panelId);
            });

            try { sessionStorage.setItem(storageKey, panelId); } catch (_) { }
            if (history.replaceState) {
                history.replaceState(null, "", "#" + encodeURIComponent(panelId));
            }

            // Close mobile drawer after selection
            if (sidebar && sidebar.classList.contains("mobile-open")) {
                sidebar.classList.remove("mobile-open");
            }

            if (scrollIntoView) {
                const main = ws.querySelector(".admin-main");
                if (main && window.innerWidth <= 960) {
                    main.scrollIntoView({ behavior: "smooth", block: "start" });
                }
            }
        }

        // Collapsible dropdown group toggles
        groupBtns.forEach(btn => {
            btn.addEventListener("click", () => {
                const group = btn.closest(".admin-nav-group");
                if (!group) return;
                setGroupOpen(group, !group.classList.contains("open"));
            });
        });

        // Expand / collapse all groups buttons
        const expandAllBtn = ws.querySelector("[data-ws-expand-all]");
        const collapseAllBtn = ws.querySelector("[data-ws-collapse-all]");
        if (expandAllBtn) {
            expandAllBtn.addEventListener("click", () => {
                ws.querySelectorAll(".admin-nav-group").forEach(g => setGroupOpen(g, true));
            });
        }
        if (collapseAllBtn) {
            collapseAllBtn.addEventListener("click", () => {
                ws.querySelectorAll(".admin-nav-group").forEach(g => setGroupOpen(g, false));
            });
        }

        // Sidebar links + KPI shortcut cards + in-panel jump links
        navLinks.forEach(link => {
            link.addEventListener("click", e => {
                e.preventDefault();
                activatePanel(link.getAttribute("data-panel"), true);
            });
        });

        kpiCards.forEach(card => {
            card.addEventListener("click", () => {
                activatePanel(card.getAttribute("data-panel"), true);
            });
        });

        ws.querySelectorAll("[data-jump-panel]").forEach(el => {
            el.addEventListener("click", e => {
                e.preventDefault();
                activatePanel(el.getAttribute("data-jump-panel"), true);
            });
        });

        // Mobile toggle
        if (mobileBtn && sidebar) {
            mobileBtn.addEventListener("click", () => {
                sidebar.classList.toggle("mobile-open");
            });
        }

        // Remember panel when submitting any form inside a panel
        ws.querySelectorAll("form").forEach(form => {
            form.addEventListener("submit", () => {
                const parentPanel = form.closest(".admin-panel[data-panel]");
                if (parentPanel) {
                    const pid = parentPanel.getAttribute("data-panel");
                    try { sessionStorage.setItem(storageKey, pid); } catch (_) { }
                }
            });
        });

        // Live client-side table search filter
        ws.querySelectorAll("[data-table-filter]").forEach(input => {
            const targetId = input.getAttribute("data-table-filter");
            const table = document.getElementById(targetId);
            if (!table) return;

            input.addEventListener("input", () => {
                const q = (input.value || "").trim().toLowerCase();
                const rows = table.querySelectorAll("tbody tr");
                let visible = 0;
                rows.forEach(row => {
                    const text = (row.textContent || "").toLowerCase();
                    const show = !q || text.includes(q);
                    row.style.display = show ? "" : "none";
                    if (show) visible++;
                });
                const counter = ws.querySelector('[data-filter-count="' + targetId + '"]');
                if (counter) {
                    counter.textContent = visible + " / " + rows.length;
                }
            });
        });

        // Restore active panel priority: server forcedPanel (e.g. search query) > URL hash > sessionStorage > default
        let initialPanel = defaultPanel;
        const hashPanel = window.location.hash ? decodeURIComponent(window.location.hash.substring(1)) : "";
        let savedPanel = "";
        try { savedPanel = sessionStorage.getItem(storageKey) || ""; } catch (_) { }

        if (forcedPanel) {
            initialPanel = forcedPanel;
        } else if (hashPanel) {
            initialPanel = hashPanel;
        } else if (savedPanel) {
            initialPanel = savedPanel;
        }

        activatePanel(initialPanel, false);

        // Expose helper globally for row buttons
        window.adminWorkspace = {
            activatePanel: activatePanel
        };
    }

    // Helper for Operations Admin medication quick-restock edit
    window.loadMedicationIntoForm = function (btn) {
        const form = document.getElementById("ops-medication-form");
        if (!form || !btn) return;
        const setVal = (name, val) => {
            const el = form.querySelector('[name="' + name + '"]');
            if (el) el.value = val ?? "";
        };
        setVal("id", btn.dataset.id);
        setVal("code", btn.dataset.code);
        setVal("nameEn", btn.dataset.nameEn);
        setVal("nameAm", btn.dataset.nameAm);
        setVal("unit", btn.dataset.unit);
        setVal("unitPrice", btn.dataset.price);
        setVal("stockQuantity", btn.dataset.stock);
        setVal("reorderLevel", btn.dataset.reorder);
        form.scrollIntoView({ behavior: "smooth", block: "center" });
        const stockEl = form.querySelector('[name="stockQuantity"]');
        if (stockEl) stockEl.focus();
    };

    window.clearMedicationForm = function () {
        const form = document.getElementById("ops-medication-form");
        if (!form) return;
        form.reset();
        const idEl = form.querySelector('[name="id"]');
        if (idEl) idEl.value = "";
    };

    if (document.readyState === "loading") {
        document.addEventListener("DOMContentLoaded", initAdminWorkspace);
    } else {
        initAdminWorkspace();
    }
})();
