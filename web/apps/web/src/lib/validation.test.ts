import { describe, expect, it } from 'vitest'
import { parseDecimal } from './validation'

describe('parseDecimal', () => {
  it('reads a dot or a comma as the decimal mark', () => {
    expect(parseDecimal('0,85')).toBe(0.85)
    expect(parseDecimal('0.85')).toBe(0.85)
    expect(parseDecimal('')).toBeNull()
    expect(parseDecimal('1.500,5')).toBeNaN()
    // A coordinate, without a language.
    expect(parseDecimal('-23.550')).toBe(-23.55)
  })

  it.each([
    ['pt-BR', '1.500', Number.NaN],
    ['pt-BR', '-12.000', Number.NaN],
    ['pt-BR', '1,500', 1.5],
    ['pt-BR', '0.500', 0.5],
    ['pt-BR', '21.5', 21.5],
    ['pt-BR', '1500', 1500],
    ['en', '1,500', Number.NaN],
    ['en', '1.500', 1.5],
    ['en', '21,5', 21.5],
  ])('in %s does not guess whether %s is a thousand', (locale, text, expected) => {
    expect(parseDecimal(text, locale)).toBe(expected)
  })
})
