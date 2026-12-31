<script setup lang="ts" generic="T extends string">
import {
  Button,
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuItem,
  DropdownMenuTrigger,
} from '@controlhome/ui'
import { Plus } from '@lucide/vue'
import type { Component } from 'vue'

/** "Add …": a menu of the kinds that can be added. */
defineProps<{
  label: string
  options: readonly { value: T; label: string; icon: Component }[]
  disabled?: boolean
}>()
const emit = defineEmits<{ add: [value: T] }>()
</script>

<template>
  <DropdownMenu>
    <DropdownMenuTrigger as-child>
      <Button type="button" variant="outline" size="sm" class="justify-self-start" :disabled="disabled">
        <Plus />
        {{ label }}
      </Button>
    </DropdownMenuTrigger>
    <DropdownMenuContent align="start">
      <DropdownMenuItem v-for="option in options" :key="option.value" @select="emit('add', option.value)">
        <component :is="option.icon" />
        {{ option.label }}
      </DropdownMenuItem>
    </DropdownMenuContent>
  </DropdownMenu>
</template>
