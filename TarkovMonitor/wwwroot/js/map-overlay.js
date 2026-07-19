(function () {
    let definition = null;
    let bounds = null;
    let rotationSin = 0;
    let rotationCos = 1;
    let inverseZoom = 1;
    const surface = () => document.getElementById("map-overlay-surface");
    const marker = () => document.getElementById("map-overlay-marker");

    function rotate(x, z, degrees) {
        if (!degrees) {
            return { x, z };
        }
        return {
            x: x * rotationCos - z * rotationSin,
            z: x * rotationSin + z * rotationCos
        };
    }

    function project(x, z) {
        const rotated = rotate(x, z, definition.coordinateRotation);
        return {
            x: rotated.x * definition.scaleX + definition.marginX,
            y: rotated.z * definition.scaleY * -1 + definition.marginY
        };
    }

    function projectedBounds() {
        if (bounds) return bounds;
        const first = definition.bounds[0];
        const second = definition.bounds[1];
        const points = [
            project(first[0], first[1]),
            project(first[0], second[1]),
            project(second[0], first[1]),
            project(second[0], second[1])
        ];
        bounds = {
            minX: Math.min(...points.map(point => point.x)),
            maxX: Math.max(...points.map(point => point.x)),
            minY: Math.min(...points.map(point => point.y)),
            maxY: Math.max(...points.map(point => point.y))
        };
        return bounds;
    }

    window.mapOverlay = {
        setMap: async function (mapDefinition, assetUrl) {
            definition = mapDefinition;
            bounds = null;
            const radians = (definition.coordinateRotation || 0) * Math.PI / 180;
            rotationSin = Math.sin(radians);
            rotationCos = Math.cos(radians);
            const host = surface();
            host.replaceChildren();
            host.dataset.tileTemplate = "";
            if (assetUrl.toLowerCase().endsWith(".svg")) {
                const text = await fetch(assetUrl).then(response => response.text());
                const documentNode = new DOMParser().parseFromString(text, "image/svg+xml");
                documentNode.querySelectorAll("script,foreignObject").forEach(node => node.remove());
                documentNode.querySelectorAll("*").forEach(node => {
                    for (const attribute of [...node.attributes]) {
                        if (attribute.name.toLowerCase().startsWith("on")) node.removeAttribute(attribute.name);
                    }
                });
                host.appendChild(document.adoptNode(documentNode.documentElement));
            } else {
                const mapImage = document.createElement("img");
                mapImage.src = assetUrl;
                mapImage.alt = mapDefinition.displayName;
                host.appendChild(mapImage);
            }
            this.hideMarker();
        },

        setLayer: function (baseLayer, selectedLayer) {
            const tileTemplate = selectedLayer?.tileTemplate || definition.baseTileTemplate;
            if (tileTemplate) {
                this.renderTiles(tileTemplate);
                return;
            }
            const svg = surface()?.querySelector("svg");
            if (!svg || !baseLayer) return;
            const known = [baseLayer, ...(definition.layers || []).map(layer => layer.svgLayer).filter(Boolean)];
            for (const id of known) {
                const element = svg.querySelector(`#${CSS.escape(id)}`);
                if (element) element.style.display =
                    id === selectedLayer?.svgLayer || (id === baseLayer && (!selectedLayer || selectedLayer.showBase)) ? "" : "none";
            }
        },

        renderTiles: function (template) {
            const host = surface();
            if (!host || host.dataset.tileTemplate === template) return;
            host.replaceChildren();
            host.dataset.tileTemplate = template;
            const bounds = projectedBounds();
            const zoom = 3;
            const scale = Math.pow(2, zoom);
            const tileSize = definition.tileSize || 256;
            const minTileX = Math.floor(bounds.minX * scale / tileSize);
            const maxTileX = Math.floor(bounds.maxX * scale / tileSize);
            const minTileY = Math.floor(bounds.minY * scale / tileSize);
            const maxTileY = Math.floor(bounds.maxY * scale / tileSize);
            for (let x = minTileX; x <= maxTileX; x++) {
                for (let y = minTileY; y <= maxTileY; y++) {
                    const tile = document.createElement("img");
                    tile.src = template.replace("{z}", zoom).replace("{x}", x).replace("{y}", y);
                    tile.style.position = "absolute";
                    tile.style.left = `${((x * tileSize / scale - bounds.minX) / (bounds.maxX - bounds.minX)) * 100}%`;
                    tile.style.top = `${((y * tileSize / scale - bounds.minY) / (bounds.maxY - bounds.minY)) * 100}%`;
                    tile.style.width = `${(tileSize / scale / (bounds.maxX - bounds.minX)) * 100}%`;
                    tile.style.height = `${(tileSize / scale / (bounds.maxY - bounds.minY)) * 100}%`;
                    host.appendChild(tile);
                }
            }
        },

        setMarkers: function (markers) {
            const host = document.getElementById("map-overlay-markers");
            if (!host) return;
            host.replaceChildren();
            if (!definition) return;
            const bounds = projectedBounds();
            for (const item of markers || []) {
                const point = project(item.x, item.z);
                const left = (point.x - bounds.minX) / (bounds.maxX - bounds.minX);
                const top = (point.y - bounds.minY) / (bounds.maxY - bounds.minY);
                if (left < 0 || left > 1 || top < 0 || top > 1) continue;
                const element = document.createElement("div");
                element.className = `map-navigation-marker map-navigation-${item.kind}`;
                element.style.left = `${left * 100}%`;
                element.style.top = `${top * 100}%`;
                element.textContent = item.icon;
                if (item.label) {
                    const label = document.createElement("span");
                    label.textContent = item.label;
                    element.appendChild(label);
                }
                host.appendChild(element);
            }
        },

        updatePosition: function (position) {
            if (!definition || !definition.positionCalibrated) {
                this.hideMarker();
                return;
            }
            const point = project(position.x, position.z);
            const bounds = projectedBounds();
            const left = (point.x - bounds.minX) / (bounds.maxX - bounds.minX);
            const top = (point.y - bounds.minY) / (bounds.maxY - bounds.minY);
            if (!Number.isFinite(left) || !Number.isFinite(top) ||
                left < -0.05 || left > 1.05 || top < -0.05 || top > 1.05) {
                this.hideMarker();
                return;
            }

            let rotation = (position.rotation || 0) + definition.coordinateRotation;
            if (definition.coordinateRotation === 90 || definition.coordinateRotation === 270) {
                rotation += 180;
            }
            const element = marker();
            element.style.display = "block";
            element.style.left = `${left * 100}%`;
            element.style.top = `${top * 100}%`;
            element.style.transform = `translate(-50%, -50%) rotate(${rotation}deg) scale(${inverseZoom})`;
        },

        updateView: function (position, scale, left, top) {
            this.updatePosition(position);
            this.setViewport(scale, left, top);
        },

        setViewport: function (scale, left, top) {
            const world = document.getElementById("map-overlay-world");
            if (!world) return;
            inverseZoom = 1 / Math.max(1, scale || 1);
            document.documentElement.style.setProperty("--map-overlay-inverse-zoom", inverseZoom);
            world.style.transform = `translate(${left * 100}%, ${top * 100}%) scale(${scale})`;
        },

        hideMarker: function () {
            const element = marker();
            if (element) {
                element.style.display = "none";
            }
        },

        clear: function () {
            definition = null;
            bounds = null;
            surface()?.replaceChildren();
            document.getElementById("map-overlay-markers")?.replaceChildren();
            this.hideMarker();
            this.setViewport(1, 0, 0);
        }
    };
})();
