import { useEffect, useRef, useState } from 'react'
import type { GeoJSONSource, Map as MapLibreMap, Marker } from 'maplibre-gl'

// Flights' maps (plan 5.4, D9, DECISIONS.md 392): MapLibre GL with OpenFreeMap's free vector tiles (no key, no cost), in a
// light or dark style to match the app. The library loads only when a map is on screen, so the rest of the app stays light.

export type Spot = { lat: number; lon: number }
export type MapLine = { from: Spot; to: Spot; highlight?: boolean; times?: number }
/** A plane on the map (L7): it moves without redrawing anything else. */
export type MapPlane = { at: Spot; track: number | null; label: string }
type Rating = 'smooth' | 'light' | 'moderate'
/**
 * Live weather on the map (L8): the US radar mosaic, turbulence and thunderstorm areas shaded by how rough, and pilot
 * reports as dots by how rough. Each layer can be off.
 */
export type MapWeather = {
  radar: boolean
  areas: { area: [number, number][]; rating: Rating; text: string }[]
  reports: { lat: number; lon: number; rating: Rating; text: string }[]
  showAreas: boolean
  showReports: boolean
}

// Iowa State's free NEXRAD radar mosaic tiles (Iowa Environmental Mesonet), credited on the map.
const RADAR = 'https://mesonet.agron.iastate.edu/cache/tile.py/1.0.0/nexrad-n0q-900913/{z}/{x}/{y}.png'
const RATE_COLOR = ['match', ['get', 'rating'], 'moderate', '#e0533d', 'light', '#F2B533', '#3fa56b'] as unknown as string

function weatherData(w: MapWeather | null) {
  return {
    areas: {
      type: 'FeatureCollection' as const,
      features: (w?.areas ?? []).map((a) => ({
        type: 'Feature' as const,
        properties: { rating: a.rating, text: a.text },
        geometry: { type: 'Polygon' as const, coordinates: [a.area[0] === a.area[a.area.length - 1] ? a.area : [...a.area, a.area[0]]] },
      })),
    },
    reports: {
      type: 'FeatureCollection' as const,
      features: (w?.reports ?? []).map((r) => ({
        type: 'Feature' as const,
        properties: { rating: r.rating, text: r.text },
        geometry: { type: 'Point' as const, coordinates: [r.lon, r.lat] },
      })),
    },
  }
}
export type MapPin = {
  at: Spot
  label: string
  /** airport: a code in a dot; hotel: the hotel; place: a saved place; visit: an airport sized by visits. */
  kind: 'airport' | 'hotel' | 'place' | 'visit'
  size?: number
  href?: string
  title?: string
}

const STYLE = { light: 'https://tiles.openfreemap.org/styles/positron', dark: 'https://tiles.openfreemap.org/styles/dark' }
const isDark = () => document.documentElement.classList.contains('dark')

function lineData(lines: MapLine[]) {
  return {
    type: 'FeatureCollection' as const,
    features: lines.map((l) => ({
      type: 'Feature' as const,
      properties: { highlight: l.highlight ? 1 : 0, width: Math.min(6, 1.5 + (l.times ?? 1) * 0.35) },
      geometry: { type: 'LineString' as const, coordinates: [[l.from.lon, l.from.lat], [l.to.lon, l.to.lat]] }, // straight, airport to airport
    })),
  }
}

function pinElement(p: MapPin, onOpen?: (href: string) => void) {
  const el = document.createElement(p.href ? 'button' : 'div')
  el.setAttribute('aria-label', p.title ?? p.label)
  if (p.title) el.title = p.title
  if (p.kind === 'visit') {
    const d = Math.round(p.size ?? 14)
    el.className = 'flex items-center justify-center rounded-full border-2 border-white bg-accent/85 text-[9px] font-bold text-white shadow'
    el.style.width = el.style.height = `${d}px`
    if (d >= 26) el.textContent = p.label
  } else if (p.kind === 'airport') {
    el.className = 'rounded-full border-2 border-white bg-accent px-1.5 py-0.5 text-[10px] font-bold leading-none text-white shadow'
    el.textContent = p.label
  } else if (p.kind === 'hotel') {
    el.className = 'rounded-full border-2 border-white bg-gold px-2 py-1 text-[11px] font-bold leading-none text-[#3a2c00] shadow'
    el.textContent = '🛏 ' + p.label
  } else {
    el.className = 'max-w-[9rem] truncate rounded-full border-2 border-white bg-good px-2 py-1 text-[11px] font-semibold leading-none text-white shadow'
    el.textContent = p.label
  }
  if (p.href && onOpen) {
    el.addEventListener('click', (e) => {
      e.stopPropagation()
      onOpen(p.href!)
    })
  }
  return el
}

function drawWeather(m: MapLibreMap, w: MapWeather | null) {
  if (!m.getSource('wx-areas')) return
  const d = weatherData(w)
  ;(m.getSource('wx-areas') as GeoJSONSource).setData(d.areas)
  ;(m.getSource('wx-reports') as GeoJSONSource).setData(d.reports)
  const show = (id: string, on: boolean) => m.getLayer(id) && m.setLayoutProperty(id, 'visibility', on ? 'visible' : 'none')
  show('radar', !!w?.radar)
  show('wx-areas', !!w?.showAreas)
  show('wx-areas-edge', !!w?.showAreas)
  show('wx-reports', !!w?.showReports)
}

/**
 * An interactive map: pan, zoom and rotate like a maps app. Lines are flights (gold when highlighted), pins are airports,
 * the hotel and saved places. With onPick, a tap on the map picks a spot (to pin a place or the hotel).
 */
export default function FlightsMap({
  lines = [],
  pins = [],
  center,
  zoom,
  height = 240,
  onPick,
  label,
  plane,
  weather = null,
}: {
  lines?: MapLine[]
  pins?: MapPin[]
  center?: Spot
  zoom?: number
  height?: number
  onPick?: (s: Spot) => void
  label: string
  plane?: MapPlane | null
  weather?: MapWeather | null
}) {
  const box = useRef<HTMLDivElement>(null)
  const map = useRef<MapLibreMap | null>(null)
  const markers = useRef<Marker[]>([])
  const planeMarker = useRef<Marker | null>(null)
  const lib = useRef<typeof import('maplibre-gl') | null>(null)
  const pick = useRef(onPick)
  const [state, setState] = useState<'loading' | 'ready' | 'failed'>('loading')
  const data = JSON.stringify({ lines, pins })
  const drawn = useRef(data)
  const wx = JSON.stringify(weather)
  const wxDrawn = useRef(wx)
  const start = useRef({ center, zoom })

  useEffect(() => {
    pick.current = onPick
    drawn.current = data
    wxDrawn.current = wx
  }, [onPick, data, wx])

  // Make the map once; it follows the app's light or dark theme.
  useEffect(() => {
    const life = { gone: false }
    let observer: MutationObserver | null = null
    // The worker is its own file; MapLibre is told where the build put it.
    Promise.all([import('maplibre-gl'), import('maplibre-gl/dist/maplibre-gl-worker.mjs?url'), import('maplibre-gl/dist/maplibre-gl.css')])
      .then(([m, worker]) => {
        if (life.gone || !box.current) return
        if (m.getWorkerUrl() !== worker.default) m.setWorkerUrl(worker.default)
        lib.current = m
        let dark = isDark()
        const created = new m.Map({
          container: box.current,
          style: dark ? STYLE.dark : STYLE.light,
          center: start.current.center ? [start.current.center.lon, start.current.center.lat] : [-104.67, 39.86],
          zoom: start.current.zoom ?? 4,
          attributionControl: { compact: true },
          cooperativeGestures: true,
        })
        created.addControl(new m.NavigationControl({ showCompass: true, visualizePitch: false }), 'top-right')
        created.on('click', (e) => pick.current?.({ lat: +e.lngLat.lat.toFixed(5), lon: +e.lngLat.lng.toFixed(5) }))
        created.on('error', () => {
          if (!created.isStyleLoaded()) setState('failed')
        })
        created.on('style.load', () => {
          // Again after a theme change, which swaps the style and its layers.
          if (!created.getSource('radar')) {
            created.addSource('radar', { type: 'raster', tiles: [RADAR], tileSize: 256, attribution: 'Radar: Iowa Environmental Mesonet' })
            created.addLayer({ id: 'radar', type: 'raster', source: 'radar', paint: { 'raster-opacity': 0.55 }, layout: { visibility: 'none' } })
            const empty = weatherData(null)
            created.addSource('wx-areas', { type: 'geojson', data: empty.areas })
            created.addLayer({ id: 'wx-areas', type: 'fill', source: 'wx-areas', paint: { 'fill-color': RATE_COLOR, 'fill-opacity': 0.18 }, layout: { visibility: 'none' } })
            created.addLayer({ id: 'wx-areas-edge', type: 'line', source: 'wx-areas', paint: { 'line-color': RATE_COLOR, 'line-width': 1.2, 'line-opacity': 0.7 }, layout: { visibility: 'none' } })
            created.addSource('wx-reports', { type: 'geojson', data: empty.reports })
            created.addLayer({
              id: 'wx-reports',
              type: 'circle',
              source: 'wx-reports',
              paint: { 'circle-color': RATE_COLOR, 'circle-radius': 5, 'circle-stroke-color': '#fff', 'circle-stroke-width': 1.5 },
              layout: { visibility: 'none' },
            })
          }
          if (!created.getSource('legs')) {
            created.addSource('legs', { type: 'geojson', data: lineData([]) })
            created.addLayer({
              id: 'legs',
              type: 'line',
              source: 'legs',
              layout: { 'line-cap': 'round', 'line-join': 'round' },
              paint: {
                'line-color': ['case', ['==', ['get', 'highlight'], 1], '#F2B533', '#4a8af4'],
                'line-width': ['case', ['==', ['get', 'highlight'], 1], 4, ['get', 'width']],
                'line-opacity': 0.9,
              },
            })
          }
          ;(created.getSource('legs') as GeoJSONSource).setData(lineData((JSON.parse(drawn.current) as { lines: MapLine[] }).lines))
          drawWeather(created, JSON.parse(wxDrawn.current) as MapWeather | null)
          setState('ready')
        })
        // The credit line opens itself as the map loads; fold it once the map settles, so it doesn't cover a small map.
        created.once('idle', () => box.current?.querySelector('.maplibregl-ctrl-attrib')?.classList.remove('maplibregl-compact-show'))
        map.current = created
        // The theme can change while the map is open.
        observer = new MutationObserver(() => {
          if (isDark() === dark) return
          dark = isDark()
          created.setStyle(dark ? STYLE.dark : STYLE.light)
        })
        observer.observe(document.documentElement, { attributes: true, attributeFilter: ['class'] })
      })
      .catch(() => setState('failed'))
    return () => {
      life.gone = true
      observer?.disconnect()
      markers.current.forEach((mk) => mk.remove())
      markers.current = []
      planeMarker.current?.remove()
      planeMarker.current = null
      map.current?.remove()
      map.current = null
    }
    // Made once; what's drawn follows below.
  }, [])

  // Draw the lines and pins, and fit them in view.
  useEffect(() => {
    const m = map.current
    const L = lib.current
    if (!m || !L || state !== 'ready') return
    const { lines: ls, pins: ps } = JSON.parse(data) as { lines: MapLine[]; pins: MapPin[] }
    ;(m.getSource('legs') as GeoJSONSource | undefined)?.setData(lineData(ls))
    markers.current.forEach((mk) => mk.remove())
    markers.current = ps.map((p) =>
      new L.Marker({ element: pinElement(p, (href) => (window.location.hash = href.replace(/^#/, ''))), anchor: 'center' }).setLngLat([p.at.lon, p.at.lat]).addTo(m),
    )
    const spots = [...ps.map((p) => p.at), ...ls.flatMap((l) => [l.from, l.to])]
    m.resize() // the box may have changed size since the map was made
    if (center && zoom) return
    if (spots.length === 1) m.jumpTo({ center: [spots[0].lon, spots[0].lat], zoom: zoom ?? 13 })
    else if (spots.length > 1) {
      const b = new L.LngLatBounds()
      spots.forEach((s) => b.extend([s.lon, s.lat]))
      m.fitBounds(b, { padding: 36, maxZoom: 14, duration: 0 })
    }
  }, [data, state, center, zoom])

  // The weather layers, redrawn when they change or are turned on or off.
  useEffect(() => {
    const m = map.current
    if (!m || state !== 'ready') return
    drawWeather(m, JSON.parse(wx) as MapWeather | null)
  }, [wx, state])

  // The plane: one marker, moved and turned in place.
  const planeAt = plane ? `${plane.at.lat},${plane.at.lon},${plane.track ?? 0},${plane.label}` : ''
  useEffect(() => {
    const m = map.current
    const L = lib.current
    if (!m || !L || state !== 'ready') return
    if (!planeAt) {
      planeMarker.current?.remove()
      planeMarker.current = null
      return
    }
    const [lat, lon, track, ...name] = planeAt.split(',')
    if (!planeMarker.current) {
      const el = document.createElement('div')
      el.className = 'text-gold drop-shadow'
      el.innerHTML =
        '<svg viewBox="0 0 24 24" width="30" height="30" fill="currentColor" stroke="#fff" stroke-width="1"><path d="M12 2c.8 0 1.4.7 1.4 1.6v5.3l7.6 4.6v2l-7.6-2.4v4.6l2.2 1.7v1.6L12 20l-3.6 1v-1.6l2.2-1.7v-4.6L3 15.5v-2l7.6-4.6V3.6C10.6 2.7 11.2 2 12 2z"/></svg>'
      planeMarker.current = new L.Marker({ element: el, anchor: 'center', rotationAlignment: 'map' }).setLngLat([+lon, +lat]).addTo(m)
    }
    planeMarker.current.setLngLat([+lon, +lat]).setRotation(+track)
    planeMarker.current.getElement().setAttribute('aria-label', name.join(','))
  }, [planeAt, state])

  return (
    <div className="relative overflow-hidden rounded-3xl neu" style={{ height }}>
      <div ref={box} className="h-full w-full" role="region" aria-label={label} />
      {state !== 'ready' && (
        <div className="absolute inset-0 flex items-center justify-center px-6 text-center text-xs text-ink-soft">
          {state === 'failed' ? 'The map needs a connection. Everything else here works without it.' : 'Loading the map…'}
        </div>
      )}
    </div>
  )
}
