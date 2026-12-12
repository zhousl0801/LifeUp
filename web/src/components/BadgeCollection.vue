<script setup lang="ts">
import { computed, onActivated, onMounted, ref } from 'vue'
import { ApiError, getApiErrorMessage } from '../api/client'
import { deleteBadge, fetchBadges, saveBadge, type BadgeOverview, type BadgeProgress, type BadgeRule } from '../api/badges'
import { createRequestId } from '../utils/request'
import BottomSheet from './BottomSheet.vue'
import MoneyAmount from './MoneyAmount.vue'

const data = ref<BadgeOverview>()
const screen = ref<'list' | 'detail' | 'edit' | 'delete'>('list')
const open = ref(false)
const draft = ref<BadgeRule>()
const selectedId = ref('')
const version = ref(0)
const creating = ref(false)
const busy = ref(false)
const error = ref('')
const conflict = ref(false)
const selected = computed(() => data.value?.badges.find(b => b.rule.id === selectedId.value))
const preview = computed(() => {
  const badges = data.value?.badges ?? []
  const latest = badges.filter(b => b.reachedOn).sort((a, b) => b.reachedOn!.localeCompare(a.reachedOn!))[0]
  const next = badges.filter(b => !b.reachedOn).sort((a, b) => (a.remaining ?? Infinity) - (b.remaining ?? Infinity))[0]
  return [latest, next].filter((b): b is BadgeProgress => !!b)
})

let loading = false
async function load(fresh = false) {
  if (loading) return
  loading = true
  error.value = ''
  try { data.value = await fetchBadges(fresh) }
  catch (cause) { error.value = getApiErrorMessage(cause, '勋章读取失败。') }
  finally { loading = false }
}
onMounted(() => load())
onActivated(() => { if (!open.value) void load() })

function detail(b: BadgeProgress) {
  selectedId.value = b.rule.id
  screen.value = 'detail'
  open.value = true
  error.value = ''
}

function edit(rule?: BadgeRule) {
  draft.value = rule ? { ...rule } : { id: createRequestId(), name: '', icon: '🏅', threshold: 100000, condition: 'first', months: 1 }
  creating.value = !rule
  selectedId.value = draft.value.id
  version.value = data.value!.version
  screen.value = 'edit'
  open.value = true
  conflict.value = false
  error.value = ''
}

function status(b: BadgeProgress) {
  if (b.reachedOn === data.value?.startDate && b.reachedOn && b.rule.condition === 'first') return '建账时已达到'
  if (b.reachedOn) return (b.earlierGap ? '最早可确认于 ' : '达成于 ') + b.reachedOn
  if (b.missingData) return '待补数据'
  return b.rule.condition === 'monthEnds' ? `已连续 ${b.consecutiveMonths} / ${b.rule.months} 个月末` : '尚未达到'
}

async function submit(removing = false) {
  if (busy.value || conflict.value) return
  busy.value = true
  error.value = ''
  try {
    if (removing) data.value = await deleteBadge(selectedId.value, version.value)
    else if (draft.value) {
      const rule = { ...draft.value, name: draft.value.name.trim(), months: draft.value.condition === 'first' ? 1 : draft.value.months }
      data.value = await saveBadge(rule, version.value)
    }
    screen.value = removing ? 'list' : 'detail'
  } catch (cause) {
    conflict.value = cause instanceof ApiError && cause.status === 409
    error.value = getApiErrorMessage(cause, '保存失败，请重试。')
  } finally { busy.value = false }
}

async function refreshConflict() {
  await load(true)
  if (error.value || !data.value) return
  version.value = data.value.version
  conflict.value = false
  if (!creating.value && !selected.value) {
    screen.value = 'list'
    error.value = '该勋章已删除。'
  }
}
</script>

<template>
  <section class="badge-card">
    <header><h2>我的勋章</h2><button v-if="data?.badges.length" @click="open = true; screen = 'list'; error = ''">全部 ›</button></header>
    <p v-if="error && !open" role="alert">{{ error }} <button @click="load(true)">重试</button></p>
    <span v-if="!data && !error" role="status">正在读取勋章…</span>
    <button v-else-if="data && !data.badges.length" @click="edit()">创建第一枚勋章</button>
    <button v-for="b in preview" :key="b.rule.id" class="badge-row" @click="detail(b)">
      <strong>{{ b.rule.icon }} {{ b.rule.name }}</strong><span>{{ status(b) }}</span>
    </button>
  </section>
  <BottomSheet :open="open" :close-disabled="busy" :title="screen === 'edit' ? '配置勋章' : '我的勋章'" @close="open = false">
    <div class="badge-content">
      <p v-if="error" role="alert">{{ error }}</p>
      <button v-if="conflict" @click="refreshConflict">读取最新配置并核对</button>
      <template v-if="screen === 'list'">
        <button v-for="b in data?.badges" :key="b.rule.id" class="badge-row" @click="detail(b)">
          <strong>{{ b.rule.icon }} {{ b.rule.name }}</strong><span>{{ status(b) }}</span>
        </button>
        <button @click="edit()">新增勋章</button>
      </template>
      <template v-else-if="screen === 'detail' && selected">
        <h3>{{ selected.rule.icon }} {{ selected.rule.name }}</h3>
        <p>{{ status(selected) }}</p>
        <p>{{ selected.rule.condition === 'first' ? '首次达到' : '连续 ' + selected.rule.months + ' 个月末达到' }}
          <MoneyAmount :value="selected.rule.threshold" /></p>
        <p v-if="selected.remaining !== null">距当前门槛还差 <MoneyAmount :value="selected.remaining" /></p>
        <button @click="screen = 'list'">全部勋章</button>
        <button @click="edit(selected.rule)">编辑</button>
        <button @click="version = data!.version; creating = false; conflict = false; screen = 'delete'">删除</button>
      </template>
      <template v-else-if="screen === 'delete' && selected">
        <p>删除「{{ selected.rule.name }}」及其达成记录？</p>
        <button :disabled="busy" @click="screen = 'detail'">取消</button>
        <button :disabled="busy || conflict" @click="submit(true)">确认删除</button>
      </template>
      <form v-else-if="draft && screen === 'edit'" @submit.prevent="submit()">
        <label>名称<input v-model="draft.name" required placeholder="例如 A6"></label>
        <label>图标<input v-model.trim="draft.icon" required></label>
        <label>门槛金额（元）<input v-model.number="draft.threshold" type="number" min="0.01" step="0.01" required></label>
        <label>达成条件<select v-model="draft.condition"><option value="first">首次达到</option><option value="monthEnds">连续月末达到</option></select></label>
        <label v-if="draft.condition === 'monthEnds'">连续月数<input v-model.number="draft.months" type="number" min="1" step="1" required></label>
        <p v-if="selected">现有配置为「{{ selected.rule.name }}」，门槛 <MoneyAmount :value="selected.rule.threshold" />。
          修改条件或金额会重算历史达成日期。</p>
        <button type="submit" :disabled="busy || conflict">{{ busy ? '保存中…' : '保存勋章' }}</button>
      </form>
    </div>
  </BottomSheet>
</template>

<style scoped>
.badge-card { margin: 14px 0; padding: 16px; border-radius: var(--radius-card); background: var(--color-bg-surface); box-shadow: var(--shadow-card); }
header, .badge-row { display: flex; align-items: center; justify-content: space-between; gap: 8px; }
h2 { font-size: 1rem; margin: 0; }
button { border: 0; background: transparent; color: var(--color-brand); padding: 10px 4px; font: inherit; }
.badge-row { width: 100%; text-align: start; color: var(--color-text-primary); }
.badge-row span { font-size: .82rem; color: var(--color-text-secondary); }
form, label { display: grid; gap: 8px; }
form { gap: 14px; }
input, select { padding: 10px; font: inherit; color: var(--color-text-primary); background: var(--color-bg-subtle); border: 1px solid var(--color-border-subtle); border-radius: 8px; }
form button { background: var(--color-brand); color: var(--color-on-brand); border-radius: 8px; }
</style>
