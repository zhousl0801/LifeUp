<script setup lang="ts">
import { computed, ref } from 'vue'
import { useUnsavedSheet } from '../composables/useUnsavedSheet'
import AppIcon from '../components/AppIcon.vue'
import AppNav from '../components/AppNav.vue'
import BottomSheet from '../components/BottomSheet.vue'
import ConfirmSheet from '../components/ConfirmSheet.vue'
import DefaultAvatar from '../components/DefaultAvatar.vue'
import { fileToAvatar, loadProfile, normalizeProfileName, saveProfile, type UserProfile } from '../utils/profile'
import { useTheme, type ThemeMode } from '../utils/theme'
import { themePresets } from '../utils/themePresets'

defineOptions({ name: 'MineView' })

const profile = ref<UserProfile>(loadProfile())
const profileSheetOpen = ref(false)
const profileSession = ref(0)
const draftName = ref('')
const draftAvatar = ref<string | null>(null)
const profileError = ref('')
const avatarBusy = ref(false)
const avatarInput = ref<HTMLInputElement | null>(null)

const { discardOpen, requestClose, resolveDiscard } = useUnsavedSheet(
  () => String(profileSession.value),
  () => profileSheetOpen.value,
  () => avatarBusy.value,
  () => ({ name: draftName.value, avatar: draftAvatar.value ?? '' }),
  () => { profileSheetOpen.value = false }
)
const themeSheetOpen = ref(false)
const { mode, preset, activePreset, resolvedTheme, setThemeMode, setThemePreset } = useTheme()
const modeLabels: Record<ThemeMode, string> = {
  system: '跟随系统',
  light: '亮色',
  dark: '暗色'
}
const themeOptions = computed(() => Object.values(themePresets).map((option) => ({
  ...option,
  preview: option.swatches[resolvedTheme.value]
})))
const themeLabel = computed(() => `${activePreset.value.label} · ${modeLabels[mode.value]}`)
const displayName = computed(() => profile.value.name || 'LifeUp')

function openProfileSheet(): void {
  draftName.value = profile.value.name
  draftAvatar.value = profile.value.avatar
  profileError.value = ''
  profileSession.value++
  profileSheetOpen.value = true
}

function chooseAvatar(): void {
  if (!avatarBusy.value) {
    avatarInput.value?.click()
  }
}

async function onAvatarChange(event: Event): Promise<void> {
  const input = event.target as HTMLInputElement
  const file = input.files?.[0]
  input.value = ''

  if (!file) {
    return
  }

  avatarBusy.value = true
  profileError.value = ''

  try {
    draftAvatar.value = await fileToAvatar(file)
  } catch (error) {
    profileError.value = error instanceof Error ? error.message : '头像处理失败，请重试。'
  } finally {
    avatarBusy.value = false
  }
}

function saveProfileChanges(): void {
  const next: UserProfile = {
    name: normalizeProfileName(draftName.value),
    avatar: draftAvatar.value
  }

  if (!saveProfile(next)) {
    profileError.value = '保存失败，浏览器存储空间可能不足。'
    return
  }

  profile.value = next
  profileSheetOpen.value = false
}
</script>

<template>
  <main class="page mine-page with-nav">
    <header class="mine-header">
      <h1>我的</h1>
    </header>

    <h2 class="settings-title">个人信息</h2>

    <div class="list-box">
      <button type="button" class="list-row" @click="openProfileSheet">
        <span>头像与昵称</span>
        <span class="list-value">
          <span class="avatar avatar-row">
            <img v-if="profile.avatar" :src="profile.avatar" alt="" />
            <DefaultAvatar v-else />
          </span>
          <b>{{ displayName }} ›</b>
        </span>
      </button>
      <RouterLink to="/salary" class="list-row">
        <span>工资档案</span>
        <b>查看 ›</b>
      </RouterLink>
    </div>

    <h2 class="settings-title">个性化设置</h2>

    <div class="list-box">
      <button type="button" class="list-row" @click="themeSheetOpen = true">
        <span>主题配色</span>
        <b class="theme-row-value">{{ themeLabel }} <span aria-hidden="true">›</span></b>
      </button>
    </div>

    <h2 class="settings-title data-title">数据管理</h2>
    <div class="list-box">
      <RouterLink to="/shortcuts" class="list-row"><span>快捷指令自动记账</span><b aria-hidden="true">›</b></RouterLink>
      <RouterLink to="/backup" class="list-row"><span>数据导出与备份</span><b aria-hidden="true">›</b></RouterLink>
    </div>

    <BottomSheet
      :open="profileSheetOpen"
      title="头像与昵称"
      subtitle="只保存在当前设备，不会同步到其他设备"
      @close="requestClose"
    >
      <div class="profile-editor">
        <div class="avatar-editor">
          <span class="avatar avatar-large">
            <img v-if="draftAvatar" :src="draftAvatar" alt="头像预览" />
            <DefaultAvatar v-else />
          </span>
          <span class="avatar-actions">
            <button type="button" class="link-action" :disabled="avatarBusy" @click="chooseAvatar">
              {{ draftAvatar ? '更换头像' : '上传头像' }}
            </button>
            <button v-if="draftAvatar" type="button" class="link-action muted" :disabled="avatarBusy" @click="draftAvatar = null">
              移除头像
            </button>
          </span>
          <input ref="avatarInput" class="file-input" type="file" accept="image/*" @change="onAvatarChange" />
        </div>

        <label class="profile-field">
          <span>昵称</span>
          <input v-model="draftName" type="text" maxlength="20" placeholder="输入昵称" />
        </label>

        <p v-if="profileError" class="profile-error" role="alert">{{ profileError }}</p>
        <p class="profile-note">支持 JPG、PNG 等图片，头像会压缩后保存在本机。</p>

        <button type="button" class="primary-button profile-save" :disabled="avatarBusy" @click="saveProfileChanges">
          保存
        </button>
      </div>
    </BottomSheet>

    <BottomSheet
      :open="themeSheetOpen"
      title="主题配色"
      @close="themeSheetOpen = false"
    >
      <fieldset class="theme-group">
        <legend>外观模式</legend>
        <div class="theme-mode-track">
          <div v-for="(label, value) in modeLabels" :key="value" class="theme-choice">
            <input
              :id="`theme-mode-${value}`"
              class="theme-radio"
              type="radio"
              name="theme-mode"
              :value="value"
              :checked="mode === value"
              @change="setThemeMode(value)"
            />
            <label :for="`theme-mode-${value}`" class="theme-mode-label">{{ label }}</label>
          </div>
        </div>
      </fieldset>

      <fieldset class="theme-group">
        <legend>主题风格</legend>
        <div class="theme-grid">
          <div v-for="option in themeOptions" :key="option.id" class="theme-choice">
            <input
              :id="`theme-preset-${option.id}`"
              class="theme-radio"
              type="radio"
              name="theme-preset"
              :value="option.id"
              :checked="preset === option.id"
              :aria-labelledby="`theme-name-${option.id}`"
              :aria-description="option.description"
              @change="setThemePreset(option.id)"
            />
            <label :for="`theme-preset-${option.id}`" class="theme-card">
              <span
                class="theme-preview"
                aria-hidden="true"
                :style="{
                  '--preview-page': option.preview.page,
                  '--preview-surface': option.preview.surface,
                  '--preview-button': option.preview.button,
                  '--preview-brand': option.preview.brand,
                  '--preview-border': option.preview.border
                }"
              >
                <span class="theme-preview-surface">
                  <span class="theme-preview-brand" />
                  <span class="theme-preview-button" />
                </span>
              </span>
              <span :id="`theme-name-${option.id}`" class="theme-card-name">{{ option.label }}</span>
              <span class="theme-card-english">{{ option.englishLabel }}</span>
              <span class="theme-card-tag">{{ option.tag }}</span>
              <span v-if="preset === option.id" class="theme-check" aria-hidden="true">
                <AppIcon name="check" />
              </span>
            </label>
          </div>
        </div>
      </fieldset>
      <p class="theme-note">主题选择保存在当前设备。</p>
    </BottomSheet>

    <ConfirmSheet
      :open="discardOpen"
      title="放弃修改？"
      message="离开后，本次修改会丢失。"
      confirm-label="放弃修改"
      cancel-label="继续编辑"
      danger
      @confirm="resolveDiscard(true)"
      @cancel="resolveDiscard(false)"
    />

    <AppNav />
  </main>
</template>

<style scoped>
.mine-header {
  margin: 4px 0 22px;
}

.mine-header h1 {
  margin: 0;
  font-size: var(--text-title1);
  font-weight: 700;
  letter-spacing: -0.6px;
}

.settings-title {
  margin: 0 0 8px 4px;
  color: var(--color-text-secondary);
  font-size: var(--text-caption);
  font-weight: 600;
}

.settings-title.data-title {
  margin-top: var(--space-6);
}

.list-box + .settings-title {
  margin-top: var(--space-6);
}

.list-box {
  overflow: hidden;
  border-radius: var(--radius-card);
  background: var(--color-bg-surface);
  box-shadow: var(--shadow-card);
}

.list-row {
  display: flex;
  justify-content: space-between;
  align-items: center;
  gap: 12px;
  box-sizing: border-box;
  width: 100%;
  min-height: 60px;
  padding: 0 18px;
  border: 0;
  background: transparent;
  color: var(--color-text-primary);
  font-size: var(--text-subhead);
  font-weight: 500;
  text-align: left;
  text-decoration: none;
  transition: background-color var(--motion-press-out) var(--ease-settle);
}

.list-row + .list-row {
  border-top: 1px solid var(--color-border-subtle);
}

@media (hover: hover) and (pointer: fine) {
  .list-row:hover {
    background: var(--color-bg-hover);
  }
}

.list-row:active {
  background: var(--color-bg-hover);
  transition-duration: var(--motion-press-in);
}

.list-row b {
  color: var(--color-text-secondary);
  font-size: var(--text-footnote);
  font-weight: 500;
}

.list-value {
  display: inline-flex;
  align-items: center;
  gap: 8px;
  min-width: 0;
}

.list-value b {
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.avatar {
  display: inline-grid;
  flex: 0 0 auto;
  overflow: hidden;
  place-items: center;
  border-radius: 50%;
  background: var(--color-brand-soft);
  color: var(--color-brand);
}

.avatar img {
  width: 100%;
  height: 100%;
  object-fit: cover;
}

.avatar-row {
  width: 28px;
  height: 28px;
}

.avatar-large {
  width: 76px;
  height: 76px;
}

.profile-editor {
  display: grid;
  gap: 16px;
}

.avatar-editor {
  display: flex;
  align-items: center;
  gap: 16px;
}

.avatar-actions {
  display: flex;
  flex-direction: column;
  align-items: flex-start;
  gap: 4px;
}

.link-action {
  min-height: 32px;
  padding: 0;
  border: 0;
  background: transparent;
  color: var(--color-brand);
  font-size: var(--text-footnote);
  font-weight: 600;
}

.link-action.muted {
  color: var(--color-text-secondary);
  font-weight: 500;
}

.file-input {
  display: none;
}

.profile-field {
  display: grid;
  gap: 8px;
  color: var(--color-text-secondary);
  font-size: var(--text-footnote);
}

.profile-field input {
  box-sizing: border-box;
  width: 100%;
  min-height: 48px;
  padding: 0 13px;
  border: 1px solid var(--color-border-control);
  border-radius: var(--radius-control);
  background: var(--color-bg-page);
  color: var(--color-text-primary);
  font-size: var(--text-body);
}

.profile-error {
  margin: 0;
  color: var(--color-error);
  font-size: var(--text-footnote);
  line-height: 1.6;
}

.profile-note {
  margin: 0;
  color: var(--color-text-secondary);
  font-size: var(--text-caption);
  line-height: 1.6;
}

.profile-save {
  width: 100%;
}

.list-row .theme-row-value {
  min-width: 0;
  text-align: right;
}

.theme-group {
  min-inline-size: 0;
  margin: 0;
  padding: 0;
  border: 0;
}

.theme-group legend {
  margin-bottom: var(--space-2);
  padding: 0;
  color: var(--color-text-primary);
  font-size: var(--text-subhead);
  font-weight: 600;
}

.theme-mode-track,
.theme-grid {
  display: grid;
  gap: var(--space-2);
}

.theme-mode-track {
  grid-template-columns: repeat(3, minmax(0, 1fr));
  gap: var(--space-1);
  padding: var(--space-1);
  border-radius: var(--radius-control);
  background: var(--color-bg-subtle);
}

.theme-grid {
  grid-template-columns: repeat(2, minmax(0, 1fr));
}

.theme-choice {
  position: relative;
  min-width: 0;
}

.theme-radio {
  position: absolute;
  width: 1px;
  height: 1px;
  margin: 0;
  clip-path: inset(50%);
}

.theme-mode-label,
.theme-card {
  box-sizing: border-box;
  height: 100%;
  min-height: var(--touch-target);
  cursor: pointer;
  overflow-wrap: anywhere;
  transition:
    background-color var(--motion-feedback) var(--ease-move),
    border-color var(--motion-feedback) var(--ease-move);
}

.theme-mode-label {
  display: grid;
  place-items: center;
  padding: var(--space-1);
  border-radius: var(--radius-control);
  color: var(--color-text-secondary);
  font-size: var(--text-footnote);
  text-align: center;
}

.theme-radio:checked + .theme-mode-label {
  background: var(--color-bg-surface);
  color: var(--color-text-primary);
  font-weight: 600;
  box-shadow: var(--shadow-card);
}

.theme-card {
  display: grid;
  align-content: start;
  justify-items: start;
  gap: var(--space-1);
  padding: var(--space-2);
  border: 1px solid var(--color-border-default);
  border-radius: var(--radius-card);
  background: var(--color-bg-surface);
}

.theme-radio:checked + .theme-card {
  border-color: var(--color-border-focus);
  background: var(--color-brand-soft);
}

.theme-radio:focus-visible + label {
  outline: 2px solid var(--color-focus-ring);
  outline-offset: 2px;
}

@media (hover: hover) and (pointer: fine) {
  .theme-radio:not(:checked) + label:hover {
    background: var(--color-bg-hover);
  }
}

.theme-preview {
  display: grid;
  justify-self: stretch;
  padding: var(--space-2);
  margin-bottom: var(--space-1);
  border: 1px solid var(--preview-border);
  border-radius: var(--radius-control);
  background: var(--preview-page);
}

.theme-preview-surface {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: var(--space-1);
  padding: var(--space-1);
  border: 1px solid var(--preview-border);
  border-radius: var(--radius-tag);
  background: var(--preview-surface);
}

.theme-preview-brand {
  width: 36%;
  height: 3px;
  background: var(--preview-brand);
}

.theme-preview-button {
  width: 26%;
  height: var(--space-3);
  border-radius: var(--radius-tag);
  background: var(--preview-button);
}

.theme-card-name {
  font-size: var(--text-subhead);
  font-weight: 600;
}

.theme-card-english,
.theme-card-tag,
.theme-note {
  color: var(--color-text-secondary);
  font-size: var(--text-caption);
}

.theme-card-tag {
  padding: 1px var(--space-1);
  border: 1px solid var(--color-border-default);
  border-radius: var(--radius-tag);
}

.theme-check {
  position: absolute;
  inset: var(--space-1) var(--space-1) auto auto;
  display: grid;
  place-items: center;
  width: 20px;
  height: 20px;
  border-radius: var(--radius-tag);
  background: var(--color-btn-primary-bg);
  color: var(--color-btn-primary-fg);
}

.theme-check .app-icon {
  width: 14px;
  height: 14px;
}

.theme-note {
  margin: 0;
}

@media (prefers-reduced-motion: reduce) {
  .theme-mode-label,
  .theme-card {
    transition: none;
  }
}
</style>
