<script setup lang="ts">
defineProps<{ section: 'hero' | 'cards'; paused?: boolean }>()
</script>

<template>
  <div v-if="section === 'hero'" class="home-skeleton skeleton-hero" :class="{ 'is-paused': paused }" aria-hidden="true">
    <div class="label-row">
      <span class="bone hero-label-bone" />
      <span class="bone visibility-bone" />
    </div>
    <div class="bone hero-value-bone" />
    <div class="change-row">
      <span class="bone change-bone" />
      <div class="scope-bones">
        <span v-for="segment in 2" :key="segment" class="bone scope-bone" />
      </div>
    </div>
    <div class="trend-placeholder">
      <svg class="trend-line" viewBox="0 0 360 120" preserveAspectRatio="none" focusable="false">
        <path :d="paused ? 'M4 64 H356' : 'M4 92 C34 94 52 70 80 78 S111 92 133 74 S178 44 208 58 S251 76 273 56 S322 64 356 32'" />
      </svg>
    </div>
    <div class="trend-caption-bones">
      <span class="bone caption-bone" />
      <span class="bone caption-bone" />
    </div>
    <div class="range-bones">
      <span v-for="range in 4" :key="range" class="bone range-bone" />
    </div>
  </div>

  <div v-else class="home-skeleton skeleton-cards" :class="{ 'is-paused': paused }" aria-hidden="true">
    <div class="skeleton-month-flow">
      <div class="month-values">
        <div v-for="metric in 2" :key="metric" class="month-metric">
          <div class="metric-heading">
            <span class="bone metric-dot-bone" />
            <span class="bone caption-bone" />
          </div>
          <span class="bone metric-value-bone" />
        </div>
      </div>
      <div class="bone month-track-bone" />
      <div class="month-surplus-bones">
        <span class="bone caption-bone" />
        <span class="bone surplus-bone" />
      </div>
    </div>

    <div class="skeleton-asset-cards">
      <div v-for="card in 5" :key="card" class="skeleton-asset-card">
        <div class="asset-heading-bones">
          <div class="asset-title-bones">
            <span class="bone asset-icon-bone" />
            <span class="bone asset-title-bone" />
          </div>
          <span class="bone asset-share-bone" />
        </div>
        <span class="bone asset-balance-bone" />
        <div class="asset-footer-bones">
          <span class="bone asset-note-bone" />
          <span class="bone asset-link-bone" />
        </div>
      </div>
    </div>
  </div>
</template>

<style scoped>
.home-skeleton {
  --bone-ink: var(--color-text-primary);
  --bone-base: var(--color-bg-subtle);
  --bone-highlight: var(--color-bg-surface);
}

.skeleton-hero {
  --bone-ink: var(--color-hero-text);
  --bone-base: var(--color-hero-surface);
  --bone-highlight: var(--color-hero-bg);
  margin-top: 8px;
}

.bone {
  position: relative;
  display: block;
  overflow: hidden;
  height: var(--bone-height, 10px);
  border-radius: var(--radius-tag);
  background: color-mix(in srgb, var(--bone-ink) var(--bone-strength, 10%), var(--bone-base));
}

.bone::after {
  position: absolute;
  inset: 0;
  background: linear-gradient(95deg, transparent, color-mix(in srgb, var(--bone-highlight) 46%, transparent), transparent);
  content: '';
  animation: skeleton-sweep 1.8s ease-in-out infinite;
}

@keyframes skeleton-sweep {
  0% { transform: translateX(-110%); }
  80%, 100% { transform: translateX(110%); }
}

.is-paused .bone {
  opacity: .78;
}

.is-paused .bone::after {
  display: none;
}

.label-row,
.change-row,
.trend-caption-bones,
.month-surplus-bones,
.asset-heading-bones,
.asset-footer-bones {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: var(--space-2);
}

.label-row { height: calc(var(--touch-target) - 16px); }
.hero-label-bone { width: 54px; }
.visibility-bone { width: 18px; margin-inline-end: 13px; }

.hero-value-bone {
  --bone-height: clamp(2.75rem, 13.5vw, 3.5rem);
  --bone-strength: 14%;
  width: min(67%, 250px);
  margin: 10px 0 12px;
  border-radius: var(--radius-control);
}

.change-row { min-height: calc(var(--touch-target) + 6px); }

.change-bone {
  --bone-height: 23px;
  width: min(42%, 142px);
  border-radius: var(--radius-pill);
}

.scope-bones {
  display: grid;
  grid-template-columns: repeat(2, var(--touch-target));
  justify-items: center;
  gap: 2px;
  padding: 3px;
}

.scope-bone {
  --bone-height: 22px;
  width: 100%;
  border-radius: var(--radius-control);
}

.trend-placeholder {
  position: relative;
  height: 120px;
  margin-top: 10px;
  border-radius: var(--radius-card);
  background: color-mix(in srgb, var(--color-hero-text) 4%, transparent);
}

.trend-line {
  width: 100%;
  height: 100%;
  fill: none;
  stroke: color-mix(in srgb, var(--color-hero-text-secondary) 46%, transparent);
  stroke-dasharray: 4 5;
  stroke-linecap: round;
}

.trend-line path { vector-effect: non-scaling-stroke; }
.trend-caption-bones { min-height: 22px; margin-bottom: 6px; }
.caption-bone { width: 48px; }

.range-bones {
  display: grid;
  grid-template-columns: repeat(4, minmax(0, 1fr));
  place-items: center;
  gap: 2px;
  height: var(--touch-target);
}

.range-bone { width: 36%; }

.skeleton-month-flow {
  margin-bottom: var(--space-3);
  padding: var(--space-4);
  border: 1px solid var(--color-border-subtle);
  border-radius: var(--radius-card);
  background: var(--color-bg-surface);
}

.month-values,
.skeleton-asset-cards {
  display: grid;
  grid-template-columns: repeat(2, minmax(0, 1fr));
}

.month-values { gap: 12px; }

.month-metric:last-child {
  display: grid;
  justify-items: end;
}

.metric-heading,
.asset-title-bones {
  display: flex;
  align-items: center;
  gap: 7px;
}

.metric-heading { min-height: 18px; }
.metric-dot-bone { --bone-height: 7px; width: 7px; border-radius: 50%; }

.metric-value-bone {
  --bone-height: calc(clamp(1rem, 5.4vw, 1.5rem) * 1.1);
  width: 65%;
  margin-top: 10px;
}

.month-track-bone {
  --bone-height: 6px;
  margin: 10px 0;
  border-radius: var(--radius-control);
}

.month-surplus-bones { min-height: 24px; }
.surplus-bone { --bone-height: 14px; width: 74px; }
.skeleton-asset-cards { gap: var(--space-3); margin-bottom: 24px; }

.skeleton-asset-card {
  --bone-ink: var(--color-asset-card-text);
  --bone-base: var(--color-asset-card-bg);
  container-type: inline-size;
  display: grid;
  grid-template-rows: auto auto 1fr;
  min-width: 0;
  gap: 5px;
  padding: 13px 13px 10px;
  border: 1px solid var(--color-asset-card-border);
  border-radius: var(--radius-card);
  background: var(--color-asset-card-bg);
}

.skeleton-asset-card:first-child {
  grid-column: 1 / -1;
  padding: 14px 16px 10px;
}

.asset-heading-bones { min-height: 21px; gap: 6px; }
.skeleton-asset-card:first-child .asset-heading-bones { min-height: 22px; }
.asset-title-bones { min-width: 0; gap: 6px; }
.asset-icon-bone { --bone-height: 17px; flex: none; width: 17px; }
.asset-title-bone { width: min(34px, 22cqi); }
.asset-share-bone { flex: none; width: min(30px, 18cqi); }

.asset-balance-bone {
  --bone-height: calc(clamp(.875rem, 13.4cqi, 1.25rem) * 1.2);
  width: 72%;
}

.skeleton-asset-card:first-child .asset-balance-bone {
  --bone-height: calc(clamp(1.375rem, 5.5vw, 1.6875rem) * 1.2);
  width: 44%;
}

.asset-footer-bones { min-height: 32px; align-items: end; padding-bottom: 3px; box-sizing: border-box; }
.asset-note-bone { width: 53%; }
.asset-link-bone { width: 23%; }

@media (prefers-reduced-motion: reduce), (forced-colors: active) {
  .bone::after { display: none; }
}

@media (forced-colors: active) {
  .bone,
  .trend-placeholder,
  .skeleton-month-flow,
  .skeleton-asset-card {
    outline: 1px solid CanvasText;
    outline-offset: -1px;
  }

  .trend-line { stroke: CanvasText; }
}
</style>
