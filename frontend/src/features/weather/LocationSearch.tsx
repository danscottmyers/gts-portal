import { useEffect, useId, useRef, useState } from 'react';
import type { KeyboardEvent as ReactKeyboardEvent } from 'react';
import { toApiError } from '../../lib/api';
import { searchLocations, type GeocodedLocationDto } from './weatherApi';

/**
 * The search fallback's combobox (design.md §7/§8): an ARIA 1.2 combobox
 * over the `ads-combobox` classes — the CSS ships with the design system,
 * this component supplies the behavior the catalog specifies:
 *
 *  - debounced (300ms) backend lookups, one request per settled query, not
 *    per keystroke; late responses of superseded queries are dropped;
 *  - keyboard operation per the ARIA pattern: ArrowDown/ArrowUp move the
 *    active option (aria-activedescendant), Enter picks it, Escape closes
 *    the listbox, Tab moves on;
 *  - a no-results state and an inline failure message (the server's own
 *    safe customer text) instead of a silent empty box.
 *
 * The list closes on input blur; options preventDefault() their mousedown
 * so clicking one never blurs the input before the click lands.
 *
 * A blank query renders an inert combobox by DERIVATION (no results, list
 * closed, status idle) — the effect only ever synchronizes the debounced
 * request, never resets state synchronously.
 */

const DEBOUNCE_MS = 300;

interface LocationSearchProps {
  /** Called with the picked location — the page fetches the report for it. */
  onSelect: (location: GeocodedLocationDto) => void;
}

type SearchStatus =
  | { kind: 'idle' }
  | { kind: 'searching' }
  | { kind: 'empty'; query: string }
  | { kind: 'error'; message: string };

const IDLE_STATUS: SearchStatus = { kind: 'idle' };

export function LocationSearch({ onSelect }: LocationSearchProps) {
  const [query, setQuery] = useState('');
  const [results, setResults] = useState<GeocodedLocationDto[]>([]);
  const [open, setOpen] = useState(false);
  const [activeIndex, setActiveIndex] = useState<number | null>(null);
  const [status, setStatus] = useState<SearchStatus>(IDLE_STATUS);

  const listboxId = useId();
  const searchSeq = useRef(0);

  const trimmed = query.trim();
  const blank = trimmed.length === 0;
  // Derived blank-inert state: whatever a previous query left behind stays
  // hidden while the input is blank (and a new search overwrites it).
  const visibleResults = blank ? [] : results;
  const listOpen = open && !blank && visibleResults.length > 0;
  const visibleStatus = blank ? IDLE_STATUS : status;

  useEffect(() => {
    if (blank) {
      // Cancel any in-flight response — a ref bump, not a state reset.
      searchSeq.current += 1;
      return;
    }
    const timer = setTimeout(() => {
      const seq = ++searchSeq.current;
      setStatus({ kind: 'searching' });
      searchLocations(trimmed)
        .then((locations) => {
          if (searchSeq.current !== seq) return; // a newer query answered first
          setResults(locations);
          setActiveIndex(null);
          setOpen(locations.length > 0);
          setStatus(locations.length > 0 ? IDLE_STATUS : { kind: 'empty', query: trimmed });
        })
        .catch((cause: unknown) => {
          if (searchSeq.current !== seq) return;
          setResults([]);
          setActiveIndex(null);
          setOpen(false);
          setStatus({ kind: 'error', message: toApiError(cause).message });
        });
    }, DEBOUNCE_MS);
    return () => clearTimeout(timer);
  }, [query, blank, trimmed]);

  const pick = (location: GeocodedLocationDto) => {
    setOpen(false);
    setActiveIndex(null);
    onSelect(location);
  };

  const handleKeyDown = (event: ReactKeyboardEvent<HTMLInputElement>) => {
    if (visibleResults.length === 0) return;
    switch (event.key) {
      case 'ArrowDown':
        // preventDefault: keep the caret still and the page unscrolled.
        event.preventDefault();
        if (!listOpen) {
          setOpen(true);
          setActiveIndex(0);
        } else {
          setActiveIndex((index) =>
            index === null ? 0 : Math.min(index + 1, visibleResults.length - 1),
          );
        }
        break;
      case 'ArrowUp':
        event.preventDefault();
        if (!listOpen) {
          setOpen(true);
          setActiveIndex(visibleResults.length - 1);
        } else {
          setActiveIndex((index) =>
            index === null ? visibleResults.length - 1 : Math.max(index - 1, 0),
          );
        }
        break;
      case 'Enter': {
        if (!listOpen) return;
        event.preventDefault();
        const location = visibleResults[activeIndex ?? 0];
        if (location) pick(location);
        break;
      }
      case 'Escape':
        // Close only — the query stays so ArrowDown can reopen the list.
        setOpen(false);
        setActiveIndex(null);
        break;
      default:
        break;
    }
  };

  return (
    <div className="ads-combobox">
      <input
        type="text"
        role="combobox"
        className="ads-combobox__input"
        aria-label="Search for a location"
        aria-expanded={listOpen}
        aria-haspopup="listbox"
        aria-autocomplete="list"
        aria-controls={listOpen ? listboxId : undefined}
        aria-activedescendant={
          listOpen && activeIndex !== null ? `${listboxId}-option-${activeIndex}` : undefined
        }
        aria-busy={visibleStatus.kind === 'searching' || undefined}
        placeholder="City, state or ZIP"
        autoComplete="off"
        value={query}
        onChange={(event) => setQuery(event.target.value)}
        onKeyDown={handleKeyDown}
        onBlur={() => setOpen(false)}
      />
      {listOpen && (
        <ul
          id={listboxId}
          role="listbox"
          aria-label="Matching locations"
          className="ads-combobox__listbox"
        >
          {visibleResults.map((location, index) => {
            const active = index === activeIndex;
            return (
              <li
                key={`${location.lat},${location.lon},${index}`}
                id={`${listboxId}-option-${index}`}
                role="option"
                aria-selected={active}
                className={
                  active
                    ? 'ads-combobox__option ads-combobox__option--active'
                    : 'ads-combobox__option'
                }
                onMouseDown={(event) => event.preventDefault()}
                onClick={() => pick(location)}
              >
                {location.label}
              </li>
            );
          })}
        </ul>
      )}
      {visibleStatus.kind === 'empty' && (
        <p className="ads-text ads-text--sm ads-text--secondary" role="status">
          No matching locations for "{visibleStatus.query}". Try a nearby city or a ZIP code.
        </p>
      )}
      {visibleStatus.kind === 'error' && (
        <p className="ads-text ads-text--sm ads-text--error" role="status">
          {visibleStatus.message}
        </p>
      )}
    </div>
  );
}
