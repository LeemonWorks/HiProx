function udpRisk(addresses, reference, connected, direct = '') {
  if (!connected) {
    return {
      label: '无法判断',
      reason: '系统代理或 TUN 未连接。',
      tone: 'unknown',
    };
  }

  if (addresses.length === 0 || reference === '') {
    return {
      label: '无法判断',
      reason: '缺少公网 UDP 地址或当前同线路的 HTTPS 地址。',
      tone: 'unknown',
    };
  }

  const referenceIsIPv6 = reference.includes(':');
  const comparable = addresses.filter(
    (address) => address.includes(':') === referenceIsIPv6,
  );

  if (comparable.length === 0) {
    return {
      label: '无法判断',
      reason: '公网 UDP 地址与 HTTPS 地址的地址族不同，无法直接比较。',
      tone: 'unknown',
    };
  }

  if (connected === true && direct !== '' && direct.includes(':') === referenceIsIPv6) {
    if (direct === reference) {
      return {
        label: '无法区分',
        reason: '直连与代理出口 IP 相同。',
        tone: 'unknown',
      };
    }

    if (comparable.includes(direct)) {
      return {
        label: '检测到直连 IP 暴露',
        reason: '同族 UDP 出口命中直连 IP，且不同于代理 IP。',
        tone: 'warn',
      };
    }

    if (comparable.some((address) => address !== reference)) {
      return {
        label: '出口异常',
        reason: '有同族 UDP 出口既不同于代理，也不同于直连。',
        tone: 'warn',
      };
    }

    return {
      label: '未见直连暴露',
      reason: '同族 UDP 出口均与代理 IP 一致。',
      tone: 'ok',
    };
  }

  if (comparable.some((address) => address !== reference)) {
    return {
      label: '可能泄露',
      reason: '至少一个同地址族的公网 UDP 出口与 HTTPS 出口不同；这一差异不能单独证实泄露。',
      tone: 'warn',
    };
  }

  return {
    label: '本次一致',
    reason: '所有可比较的同地址族公网 UDP 出口均与 HTTPS 出口一致，仅说明本次检测结果一致。',
    tone: 'ok',
  };
}
